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
    private static readonly string[] HubKeys = [.. HubKeyStore.ConnectionKeys];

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
        var mine = batch.Add("select suggest from person_ai where user_id = $1", static r => r.GetBoolean(0), c.UserId);
        await batch.RunAsync(c.Ct);
        var (configured, usable) = available();
        return new AiChoice(usable, mine.Items.Count == 0 || mine.Items[0], configured);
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
            insert into person_ai (user_id, suggest) values ($1, $2)
            on conflict (user_id) do update set suggest = excluded.suggest
            """, c.Ct, c.UserId, c.In.Suggest);
        return new None();
    }
}
