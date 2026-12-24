using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Todo.Logic;
using Todo.Services;

namespace Todo.Ai;

/// <summary>Whether the AI can be used by the caller, read in the batch of a service the way the base's <see cref="ReadAiState"/> reads it: a hub is set up (its keys are complete) and the person switched the AI on in the base's card.</summary>
internal static class AiAvailability
{
    private static readonly string[] HubKeys = [HubKeyStore.UrlKey, HubKeyStore.InnerUrlKey, HubKeyStore.KeyKey, HubKeyStore.AiUrlKey, HubKeyStore.AiInnerUrlKey, HubKeyStore.AiKeyKey];

    /// <summary>Queues the two statements; the returned function answers after the batch ran.</summary>
    public static Func<(bool Configured, bool Available)> Queue(SqlBatch batch, HubKeyStore keys, Guid user)
    {
        var hub = batch.Add("select key, value::text from instance_settings where key = any($1)", static r => (Key: r.GetString(0), Json: r.GetString(1)), (object)HubKeys);
        var mine = batch.Add("select value::text from user_settings where user_id = $1 and key = $2", static r => r.GetString(0), user, HubAi.EnabledKey);
        return () =>
        {
            var configured = keys.AiFrom(hub.Items.ToDictionary(r => r.Key, r => r.Json)).Complete;
            return (configured, configured && mine.Items.Count > 0 && mine.Items[0] == "true");
        };
    }
}

/// <summary>What the caller's AI switches are (docs/ARCHITECTURE.md, section 13): whether the AI can be used at all, and the two switches of todo (no row: both on). One batch.</summary>
[NoTool("a person's own AI switches are theirs on the page; an AI reads them through read_settings")]
public sealed class ReadAiChoice(HubKeyStore keys) : Service<None, AiChoice>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override ValueTask<Result<AiChoice>> Run(Call<None> c) => ReadAsync(c);

    /// <summary>The read itself, for the page's service and for <see cref="ReadSettings"/>.</summary>
    internal async ValueTask<Result<AiChoice>> ReadAsync(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var available = AiAvailability.Queue(batch, keys, c.UserId);
        var mine = batch.Add("select suggest, weekly from person_ai where user_id = $1", static r => (Suggest: r.GetBoolean(0), Weekly: r.GetBoolean(1)), c.UserId);
        await batch.RunAsync(c.Ct);
        var (configured, usable) = available();
        return new AiChoice(usable, mine.Items.Count == 0 || mine.Items[0].Suggest, mine.Items.Count == 0 || mine.Items[0].Weekly, configured);
    }
}

/// <summary>Saves the caller's own two switches. The row is the person's; nobody else's is ever touched.</summary>
[Tool]
public sealed class SaveAiChoice : ToolWrite<AiChoiceInput, None>
{
    // it goes out: switched on, titles go to the AI by themselves, so an AI asks the person each time before it opens that for itself
    public override ServiceInfo Info => new(Op.Write, "items.read") { GoesOut = true };

    protected override async ValueTask<Result<None>> Write(Call<AiChoiceInput> c)
    {
        await c.Tx.ExecAsync("""
            insert into person_ai (user_id, suggest, weekly) values ($1, $2, $3)
            on conflict (user_id) do update set suggest = excluded.suggest, weekly = excluded.weekly
            """, c.Ct, c.UserId, c.In.Suggest, c.In.Weekly);
        return new None();
    }
}

/// <summary>
/// What Today needs of the AI in one batch: whether to show its entry points, and this week's card (the person's own entries that are still open, or archived and not yet put back, of items they still see and may remove (a line made before that rule for an item only shared with them is left out); an archived line stays on the card after its week until it is put back, so nothing the card archived is lost). A person who
/// switched the card off gets none. Nothing is made here: the card is made by the round (<see cref="WeekCardRound"/>).
/// </summary>
[Tool]
public sealed class ReadWeekCard(HubKeyStore keys, Zones zones, TimeProvider time) : Service<None, AiToday>
{
    public override ServiceInfo Info => new(Op.Read, "items.read") { ForeignText = true };

    protected override async ValueTask<Result<AiToday>> Run(Call<None> c)
    {
        var week = WeekCandidates.WeekStart(Days.Today(zones, c.Caller, time));
        var batch = c.Sql.Batch();
        var available = AiAvailability.Queue(batch, keys, c.UserId);
        var weekly = batch.Add("select weekly from person_ai where user_id = $1", static r => r.GetBoolean(0), c.UserId);
        var entries = batch.Add($"""
            select e.id, e.item_id, i.title, e.reason, e.days, e.hint, e.state, i.rule_kind is not null
            from ai_week_entry e join item i on i.id = e.item_id
            where e.user_id = $1 and {Visible.Item} and {Visible.ItemRemovable}
              and ((e.week_start = $2 and e.state in ('open', 'dropped')) or (e.week_start < $2 and e.state = 'dropped' and i.state = 'dropped'))
            order by e.week_start = $2 desc, e.week_start desc, e.position limit 50
            """, static r => new WeekEntry(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetString(6), r.GetBoolean(7)), c.UserId, week);
        await batch.RunAsync(c.Ct);
        var on = weekly.Items.Count == 0 || weekly.Items[0];
        var (configured, usable) = available();
        return new AiToday(usable, on && entries.Items.Count > 0 ? [.. entries.Items] : null, configured);
    }
}
