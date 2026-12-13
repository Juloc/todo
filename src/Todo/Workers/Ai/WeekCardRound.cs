using Base.Data;
using Base.Service;
using Npgsql;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Ai;

/// <summary>
/// One round of the weekly card (docs/ARCHITECTURE.md, section 13): for every person of the household who has not switched the card off and has none for this week yet, and for whom the AI can be used, pick what has been lying around by plain rules
/// (<see cref="WeekCandidates"/>, over what the person sees: the one visibility condition) and ask the AI for one short sentence for each (one call). The card and its entries are written in ONE transaction and the card's key is (person, week), so a
/// restart, a second round or a second instance never makes it twice. The week starts on Monday in the installation's zone (<see cref="Zones.Default"/>), like the reminders. A call that fails does not stop the card: it is stored without sentences
/// (an hourly retry would burn the person's daily limit for decoration); only "the AI is off" and "the limit is reached" (nothing went to the hub) leave it for the next round. A fault of one person never stops the next.
/// </summary>
public sealed class WeekCardRound(NpgsqlDataSource db, IAiClient ai, Zones zones, ILogger<WeekCardRound> log)
{
    public async Task RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zones.Default).DateTime);
        var week = WeekCandidates.WeekStart(today);
        var people = await db.QueryAsync($"""
            select u.id from users u left join person_ai p on p.user_id = u.id
            where {Family.Person} and coalesce(p.weekly, true) and not exists (select 1 from ai_week_card c where c.user_id = u.id and c.week_start = $1) order by u.id
            """, r => r.GetGuid(0), ct, week);
        foreach (var user in people)
        {
            try { await ForPersonAsync(user, today, week, ct); }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("The weekly card of a person failed ({Type}).", e.GetType().Name); }       // never the text: it can carry a title
        }
    }

    /// <summary>The items a person sees and may remove (the household's and their own, not one only shared with them: the card can archive) that the card may point at: open, top-level, not paused, not given to somebody else, not rotating. The person is <c>$1</c> (the visibility condition).</summary>
    internal static async Task<List<WeekItem>> CandidatesAsync(SqlScope scope, Guid user, CancellationToken ct) =>
        await scope.QueryAsync($"""
            select i.id, i.title, i.rule_kind, i.rule_n, i.rule_unit, i.rule_days, i.starts_on, i.due_on, i.created_at, i.updated_at, h.last_done, h.last_due
            from item i left join lateral (select max(k.done_on) as last_done, max(k.due_on) as last_due from completion k where k.item_id = i.id) h on true
            where {Visible.Item} and {Visible.ItemRemovable} and i.parent_id is null and i.state = 'open' and not i.paused
              and (i.assignee_id is null or i.assignee_id = $1) and not exists (select 1 from item_rotation r where r.item_id = i.id)
            """, r => new WeekItem(r.GetGuid(0), r.GetString(1),
                r.IsDBNull(2) ? null : new Rule(r.GetString(2), r.GetInt16(3), r.GetString(4), r.IsDBNull(5) ? 0 : r.GetInt16(5)),
                r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7),
                DateOnly.FromDateTime(r.GetFieldValue<DateTimeOffset>(8).UtcDateTime), DateOnly.FromDateTime(r.GetFieldValue<DateTimeOffset>(9).UtcDateTime),
                r.IsDBNull(10) ? null : r.GetFieldValue<DateOnly>(10), r.IsDBNull(11) ? null : r.GetFieldValue<DateOnly>(11)), ct, user);

    private async Task ForPersonAsync(Guid user, DateOnly today, DateOnly week, CancellationToken ct)
    {
        if (!await ai.AvailableAsync(user, ct)) return;
        IReadOnlyList<WeekPick> picks;
        await using (var scope = new SqlScope(db)) picks = WeekCandidates.Pick(await CandidatesAsync(scope, user, ct), today);
        var hints = new Dictionary<int, string>();
        if (picks.Count > 0)
        {
            var answer = await ai.AskAsync(user, AiPrompts.WeekPurpose, AiPrompts.WeekSystem, AiPrompts.WeekText(picks), 700, ct);
            if (!answer.Ok && answer.Error!.Code is "ai_off" or "ai_limit") return;           // nothing went to the hub: the next round tries again
            if (answer.Ok && AiAnswers.Hints(answer.Value, picks.Count) is { Ok: true } read) hints = read.Value;
        }
        await using var tx = await SqlTx.BeginAsync(db, ct);
        if (await tx.ExecAsync("insert into ai_week_card (user_id, week_start) values ($1, $2) on conflict do nothing", ct, user, week) == 1)
            for (var k = 0; k < picks.Count; k++)
                await tx.ExecAsync("insert into ai_week_entry (id, user_id, week_start, item_id, reason, days, hint, position) values ($1, $2, $3, $4, $5, $6, $7, $8)", ct,
                    Base.Core.Ids.New(), user, week, picks[k].ItemId, picks[k].Reason, picks[k].Days, hints.GetValueOrDefault(k + 1), (short)k);
        await tx.CommitAsync(ct);
    }
}

/// <summary>The timed work of the weekly card: a round at the start and then every half hour (a card is made once a week, so most rounds find nothing to do). The round is a method so a test runs one itself.</summary>
internal sealed class WeekCardWorker(WeekCardRound round, TimeProvider time, ILogger<WeekCardWorker> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            do
            {
                try { await round.RunAsync(time.GetUtcNow(), stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of the weekly card failed ({Type}).", e.GetType().Name); }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
