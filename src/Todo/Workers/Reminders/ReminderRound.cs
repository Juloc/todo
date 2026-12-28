using System.Net;
using System.Text;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Npgsql;
using Todo.Logic;
using Todo.Services;

namespace Todo.Reminders;

/// <summary>
/// One round of the reminders (docs/ARCHITECTURE.md, section 10; CONTRACT-04): for every person who signed in through the hub (the message names their hub <c>sub</c>) and has not switched reminders off, read the person's Today the way
/// the page does (<see cref="ReadToday.LoadAsync"/>: the one visibility condition) and queue what <see cref="ReminderRules.Pick"/> says through the base's <see cref="HubMessages"/>. Each message is queued in the same transaction that writes its
/// row of <c>reminder_sent</c>, and that row is the key of "once": a restart, a second round or a second instance sends nothing twice. Quiet hours and limits are the hub's. A fault of one person never stops the next.
/// The day and the minute are those of the person's own zone (their choice, else their device's, else the installation's: <see cref="Zones.Of"/>), the texts those of the default language (the hub has one text per message).
/// </summary>
public sealed class ReminderRound(NpgsqlDataSource db, HubMessages messages, Zones zones, TextCatalog texts, ILogger<ReminderRound> log)
{
    internal static readonly string PeopleSql = $"""
        select u.id, u.hub_sub, coalesce(r.at_minute, {ReminderRules.DefaultMinute})::int,
            (select value #>> '{"{}"}' from user_settings s where s.user_id = u.id and s.key = '{Zones.Key}'),
            (select value #>> '{"{}"}' from user_settings s where s.user_id = u.id and s.key = '{Zones.DeviceKey}')
        from users u left join person_reminder r on r.user_id = u.id
        where u.hub_sub is not null and {Family.Person} and coalesce(r.enabled, true) order by u.id
        """;

    public async Task RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        foreach (var (user, sub, at, choice, device) in await db.QueryAsync(PeopleSql, r => (r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)), ct))
        {
            var (day, minute) = ReminderRules.Local(now, zones.Of(choice, device));
            try { await ForPersonAsync(user, sub, day, minute, ReminderRules.TimeHasCome(minute, at), now, ct); }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("Reminders of a person failed ({Type}).", e.GetType().Name); }       // never the text: it can carry a name
        }
        await db.ExecAsync("delete from reminder_sent where sent_at < $1", ct, now.AddDays(-30));
    }

    private async Task ForPersonAsync(Guid user, string sub, DateOnly day, int minute, bool timeHasCome, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = new SqlScope(db);
        var data = await ReadToday.LoadAsync(scope, user, day, day, ct);
        var view = TodayPlan.Plan(data.Items, data.Done, day, day, data.Capped, user, data.Book);
        var ids = data.Items.Where(i => i.Rotates).Select(i => i.Id).Concat(view.Rows.Select(r => r.Item.Id)).Distinct().ToArray();
        if (ids.Length == 0) return;
        var silent = (await scope.QueryAsync("select id from item where id = any($1::uuid[]) and no_reminder", r => r.GetGuid(0), ct, ids)).ToHashSet();
        var turned = (await scope.QueryAsync("select distinct k.item_id from completion k where k.item_id = any($1::uuid[]) and k.done_at > $2 and k.done_by is distinct from $3",
            r => r.GetGuid(0), ct, ids, now - ReminderRules.TurnWindow, user)).ToHashSet();
        var picks = ReminderRules.Pick(data.Items, view, data.Book, user, day, minute, timeHasCome, silent, turned);
        await DayAsync(user, sub, day, [.. picks.Where(p => p.Kind == ReminderRules.Due)], now, ct);
        foreach (var pick in picks.Where(p => p.Kind != ReminderRules.Due))
        {
            await using var tx = await SqlTx.BeginAsync(db, ct);
            var fresh = await tx.ExecAsync("insert into reminder_sent (user_id, item_id, kind, occurrence, minute, sent_at) values ($1, $2, $3, $4, $5, $6) on conflict do nothing", ct,
                user, pick.Item.Id, pick.Kind, pick.Occurrence, (short)pick.Minute, now);
            if (fresh == 1) await messages.QueueAsync(tx, Of(pick, sub), ct);
            await tx.CommitAsync(ct);
        }
    }

    /// <summary>
    /// What is due today is ONE message a day (27 Dec: ten tasks were ten messages at once, and the hub drops all but five an hour). Every item gets its row, so nothing is said twice; a day that had its message gets no second one.
    /// </summary>
    private async Task DayAsync(Guid user, string sub, DateOnly day, ReminderPick[] due, DateTimeOffset now, CancellationToken ct)
    {
        if (due.Length == 0) return;
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await tx.QueryAsync("select 1 from users where id = $1 for update", r => 1, ct, user);           // two rounds at once: one says it
        var had = (await tx.QueryAsync("select 1 from reminder_sent where user_id = $1 and kind = $2 and occurrence = $3 limit 1", r => 1, ct, user, ReminderRules.Due, day)).Count > 0;
        await tx.ExecAsync("insert into reminder_sent (user_id, item_id, kind, occurrence, sent_at) select $1, x, $3, $4, $5 from unnest($2::uuid[]) x on conflict do nothing", ct, user, due.Select(p => p.Item.Id).ToArray(), ReminderRules.Due, day, now);
        if (!had) await messages.QueueAsync(tx, due.Length == 1 ? Of(due[0], sub) : Of(due, day, sub), ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The one message of a day with several tasks: how many, then the first titles and how many more.</summary>
    internal HubMessage Of(ReminderPick[] due, DateOnly day, string sub)
    {
        string Text(string key) => WebUtility.HtmlDecode(Encoding.UTF8.GetString(texts.For(null).Get(key)));
        string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        const int shown = 3;
        var names = string.Join(", ", due.Take(shown).Select(p => Cut(Line(p.Item.Title), 60)));
        var body = due.Length <= shown ? names : Text("rem.day.more").Replace("{list}", names, StringComparison.Ordinal).Replace("{n}", N(due.Length - shown), StringComparison.Ordinal);
        return new HubMessage("todo." + ReminderRules.Due, Cut(Text("rem.day.title").Replace("{n}", N(due.Length), StringComparison.Ordinal), HubMessage.MaxTitle), Cut(body, HubMessage.MaxBody), HubAudience.OfPerson(sub),
            "/", "day:" + day.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The message of a pick, cut to the hub's limits before it is handed over (so queueing never throws): the item's title, one line of text, and the address of the item.</summary>
    internal HubMessage Of(ReminderPick pick, string sub)
    {
        var key = pick.Kind switch { ReminderRules.Turn => "rem.turn.body", ReminderRules.Time => "rem.time.body", _ => "rem.due.body" };
        var clock = pick.Item.Time?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var body = WebUtility.HtmlDecode(Encoding.UTF8.GetString(texts.For(null).Get(key))).Replace("{t}", clock, StringComparison.Ordinal);
        return new HubMessage("todo." + pick.Kind, Cut(Line(pick.Item.Title), HubMessage.MaxTitle), Cut(Line(body), HubMessage.MaxBody), HubAudience.OfPerson(sub),
            "/items/" + pick.Item.Id.ToString("D"), pick.Kind + ":" + pick.Item.Id.ToString("N") + ":" + pick.Occurrence.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + (pick.Minute < 0 ? "" : ":" + pick.Minute.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static string Line(string text)
    {
        var line = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return line.Length == 0 ? "-" : line;
    }

    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var n = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..n].TrimEnd();
    }
}

/// <summary>The timed work of the reminders: a round every minute. Its own scope per person, never a request's caller. The round is a method so a test runs one itself.</summary>
internal sealed class ReminderWorker(ReminderRound round, TimeProvider time, ILogger<ReminderWorker> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    /// <summary>How long from <paramref name="now"/> to the next round: one second after the next full minute, so a message of 09:00 goes at 09:00, not up to a minute late.</summary>
    internal static TimeSpan Wait(DateTimeOffset now) => Tick - TimeSpan.FromTicks(now.Ticks % Tick.Ticks) + TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            do
            {
                try { await round.RunAsync(time.GetUtcNow(), stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of reminders failed ({Type}).", e.GetType().Name); }
                await Task.Delay(Wait(time.GetUtcNow()), time, stop);
            } while (!stop.IsCancellationRequested);
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}

public static class ReminderHost
{
    /// <summary>Registers the round and its worker (the worker runs only while the app says it sends messages, which Todo does: <c>BaseAppOptions.SendsHubMessages</c>).</summary>
    public static void AddReminders(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<ReminderRound>();
        builder.Services.AddSingleton<ReminderWorker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ReminderWorker>());
    }
}
