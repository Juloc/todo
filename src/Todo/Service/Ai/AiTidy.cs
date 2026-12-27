using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Npgsql;
using Todo.Logic;
using Todo.Services;

namespace Todo.Ai;

/// <param name="Choices">What each task's choice showed, whether its box was ticked and whether the person set it himself.</param>
/// <param name="Groups">The choice of each block.</param>
public sealed record TidyDraft(Dictionary<Guid, (string What, bool On, bool Own)> Choices, Dictionary<string, string> Groups);

/// <summary>The proposals of "Aufräumen", kept in memory only, per person and run: for <see cref="Life"/>, at most <see cref="Max"/> of them (the oldest goes first). Nothing of one is written to the database or a log.</summary>
public sealed class TidyProposals(TimeProvider time)
{
    public const int Max = 100;
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(30);

    private readonly Dictionary<(Guid User, Guid Run), (DateTimeOffset At, TidyProposed[] Items)> _kept = [];

    private readonly Dictionary<(Guid User, Guid Run), TidyDraft> _drafts = [];

    /// <summary>What the person chose so far in this run, kept beside the proposals (only while they are), so leaving the window loses nothing.</summary>
    public void Note(Guid user, Guid run, TidyDraft draft)
    {
        lock (_kept)
        {
            Forget();
            if (_kept.ContainsKey((user, run))) _drafts[(user, run)] = draft;
        }
    }

    public TidyDraft? DraftOf(Guid user, Guid run)
    {
        lock (_kept)
        {
            Forget();
            return _drafts.GetValueOrDefault((user, run));
        }
    }

    public void Keep(Guid user, Guid run, TidyProposed[] items)
    {
        lock (_kept)
        {
            Forget();
            _kept.Remove((user, run));
            _drafts.Remove((user, run));
            while (_kept.Count >= Max) Drop(_kept.MinBy(x => x.Value.At).Key);
            _kept[(user, run)] = (time.GetUtcNow(), items);
        }
    }

    public TidyProposed[]? Of(Guid user, Guid run)
    {
        lock (_kept)
        {
            Forget();
            return _kept.TryGetValue((user, run), out var kept) ? kept.Items : null;
        }
    }

    private void Forget()
    {
        var since = time.GetUtcNow() - Life;
        foreach (var key in _kept.Where(x => x.Value.At <= since).Select(x => x.Key).ToArray()) Drop(key);
    }

    private void Drop((Guid User, Guid Run) key)
    {
        _kept.Remove(key);
        _drafts.Remove(key);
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
        if (!c.In.Ask) return new TidyProposal(kept.Of(c.UserId, c.In.Run));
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
        TidyProposed[] items = [.. all];
        kept.Keep(c.UserId, c.In.Run, items);
        return new TidyProposal(items);
    }
}
