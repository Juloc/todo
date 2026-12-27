using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Npgsql;
using Todo.Logic;
using Todo.Services;

namespace Todo.Ai;

/// <param name="What">What the task's choice showed.</param>
/// <param name="On">Whether its box was ticked.</param>
/// <param name="Own">Whether the person set it himself.</param>
/// <param name="Edit">What the person changed in the card: title, area, repeat.</param>
public sealed record TidyPick(string What, bool On, bool Own, TidyEdit? Edit = null);

/// <param name="Choices">The choice of each task.</param>
/// <param name="Groups">The choice of each block.</param>
public sealed record TidyDraft(Dictionary<Guid, TidyPick> Choices, Dictionary<string, string> Groups);

/// <summary>
/// The proposals of "Aufräumen" and what the person chose so far, one per person in <c>tidy_draft</c>: leaving the window, closing the app or a restart loses nothing (27 Dec: a whole review was gone by going back).
/// The next ask replaces them; after <see cref="Life"/> they are no longer shown.
/// </summary>
public sealed class TidyProposals(NpgsqlDataSource db, TimeProvider time)
{
    public static readonly TimeSpan Life = TimeSpan.FromDays(7);

    public async ValueTask KeepAsync(Guid user, TidyProposed[] items, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("insert into tidy_draft (user_id, made_at, items) values ($1, $2, $3::jsonb) on conflict (user_id) do update set made_at = excluded.made_at, items = excluded.items, chosen = null");
        cmd.Parameters.AddWithValue(user); cmd.Parameters.AddWithValue(time.GetUtcNow()); cmd.Parameters.AddWithValue(JsonSerializer.Serialize(items));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>What the person chose so far; nothing when there is no proposal of theirs.</summary>
    public async ValueTask NoteAsync(Guid user, TidyDraft draft, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("update tidy_draft set chosen = $2::jsonb where user_id = $1");
        cmd.Parameters.AddWithValue(user); cmd.Parameters.AddWithValue(JsonSerializer.Serialize(draft));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async ValueTask<(TidyProposed[]? Items, TidyDraft? Draft)> OfAsync(Guid user, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("select items::text, chosen::text from tidy_draft where user_id = $1 and made_at > $2");
        cmd.Parameters.AddWithValue(user); cmd.Parameters.AddWithValue(time.GetUtcNow() - Life);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return (null, null);
        return (JsonSerializer.Deserialize<TidyProposed[]>(r.GetString(0)), r.IsDBNull(1) ? null : JsonSerializer.Deserialize<TidyDraft>(r.GetString(1)));
    }
}

/// <summary>
/// What the AI proposes for every overdue item of "Aufräumen" (docs/ARCHITECTURE.md, section 13): the items of <see cref="ReadTidy"/>, numbered, with title, day, area, labels and "repeats" only, in calls of at most <see cref="Batch"/>; the answers
/// are read strictly (<see cref="AiAnswers.Tidy"/>). A proposal, nothing saved: the person chooses on the page and <see cref="ApplyTidy"/> changes. The items of a call that failed are "unsure"; only when every call failed is it an error,
/// and what was kept stays. Execute: it reads through its own scope and calls the hub, outside any transaction.
/// </summary>
[NoTool("the AI proposes to a person on a page, not through a tool")]
public sealed class ProposeTidy(NpgsqlDataSource db, IAiClient ai, TidyProposals kept, Zones zones, TimeProvider time) : Service<TidyProposalInput, TidyProposal>
{
    public const int Batch = 80;

    public override ServiceInfo Info => new(Op.Execute, "items.write");

    protected override async ValueTask<Result<TidyProposal>> Run(Call<TidyProposalInput> c)
    {
        if (!c.In.Ask)
        {
            var (items, draft) = await kept.OfAsync(c.UserId, c.Ct);
            return new TidyProposal(items, draft);
        }
        if (!await ai.AvailableAsync(c.UserId, c.Ct)) return AiCodes.OffError();
        var today = Days.Today(zones, c.Caller, time);
        TidyList list;
        await using (var scope = new SqlScope(db)) list = await ReadTidy.ReadAsync(scope, c.UserId, today, null, c.Ct);

        var all = new List<TidyProposed>(list.Items.Length);
        var system = AiPrompts.TidySystem(today, c.In.Language);
        Error? failed = null;
        var answered = 0;
        foreach (var batch in list.Items.Chunk(Batch))
        {
            var lines = batch.Select(i => new TidyLine(i.Title, i.Day, i.AreaName, [.. i.Labels.Select(l => l.Name)], i.Repeats)).ToArray();
            var answer = await ai.AskAsync(c.UserId, AiPrompts.TidyPurpose, system, AiPrompts.TidyText(lines), 6000, c.Ct);
            var read = answer.Ok ? AiAnswers.Tidy(answer.Value, [.. lines.Select(l => l.Repeats)]) : answer.Error!;
            if (read.Ok) answered++;
            else failed ??= read.Error;
            all.AddRange(batch.Select((i, k) => read.Ok ? new TidyProposed(i.Id, read.Value[k].What, read.Value[k].Reason) : new TidyProposed(i.Id, "unsure", "")));
        }
        if (answered == 0 && failed is not null) return failed;
        TidyProposed[] made = [.. all];
        await kept.KeepAsync(c.UserId, made, c.Ct);
        return new TidyProposal(made);
    }
}
