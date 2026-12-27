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
/// What the AI proposes for every overdue item of "Aufräumen" (docs/ARCHITECTURE.md, section 13): the items of <see cref="ReadTidy"/>, numbered, with title, day, area, labels, "repeats" and which have the same title, and the names of the areas, in calls of at most <see cref="Batch"/>; the answers
/// are read strictly (<see cref="AiAnswers.Tidy"/>). A proposal, nothing saved: the person chooses on the page and <see cref="ApplyTidy"/> changes. The items of a call that failed are "unsure"; only when every call failed is it an error,
/// and what was kept stays. Execute: it reads through its own scope and calls the hub, outside any transaction.
/// </summary>
[NoTool("the AI proposes to a person on a page, not through a tool")]
public sealed class ProposeTidy(NpgsqlDataSource db, IAiClient ai, TidyProposals kept, Zones zones, TimeProvider time, Permissions permissions) : Service<TidyProposalInput, TidyProposal>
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

        var same = SameTitle(list.Items);
        var areas = list.Areas.Select(a => a.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
        var answers = new AiAnswers.TidyAnswer[list.Items.Length];
        Array.Fill(answers, new("unsure", ""));
        var system = AiPrompts.TidySystem(today, c.In.Language);
        Error? failed = null;
        var answered = 0;
        var at = 0;
        foreach (var batch in list.Items.Chunk(Batch))
        {
            var lines = batch.Select(i => new TidyLine(i.Title, i.Day, i.AreaName, [.. i.Labels.Select(l => l.Name)], i.Repeats, same.TryGetValue(i.Id, out var g) ? g.Number : null)).ToArray();
            var answer = await ai.AskAsync(c.UserId, AiPrompts.TidyPurpose, system, AiPrompts.TidyText(lines, areas), 6000, c.Ct);
            var read = answer.Ok ? AiAnswers.Tidy(answer.Value, [.. lines.Select(l => l.Repeats)]) : answer.Error!;
            if (read.Ok) { answered++; read.Value.CopyTo(answers, at); }
            else failed ??= read.Error;
            at += batch.Length;
        }
        if (answered == 0 && failed is not null) return failed;
        var made = Proposals(list, answers, same, permissions.Has(c.Caller!.Role, "areas.write"));
        await kept.KeepAsync(c.UserId, made, c.Ct);
        return new TidyProposal(made);
    }

    /// <summary>
    /// The items whose title (case and spaces aside) another one has too: the number of their group and whether a newer one stands for it. The newest stands for them (a repeating one among them always): an imported repetition comes
    /// as single tasks.
    /// </summary>
    private static Dictionary<Guid, (int Number, bool Older)> SameTitle(TidyItem[] items)
    {
        var found = new Dictionary<Guid, (int, bool)>();
        var number = 0;
        foreach (var group in items.GroupBy(i => string.Concat(i.Title.Where(ch => !char.IsWhiteSpace(ch))).ToUpperInvariant()).Where(g => g.Count() > 1))
        {
            number++;
            var newest = group.OrderByDescending(i => i.Repeats).ThenByDescending(i => i.Day).First();
            foreach (var i in group) found[i.Id] = (number, i.Id != newest.Id && !i.Repeats);
        }
        return found;
    }

    /// <summary>
    /// The answers as what the cards are filled with: only what changes something and the person may change. An older one of a title is "done" and nothing else. An area of the answer's name is taken; a name nobody has is a new list
    /// only when at least three items were given it.
    /// </summary>
    private static TidyProposed[] Proposals(TidyList list, AiAnswers.TidyAnswer[] answers, Dictionary<Guid, (int Number, bool Older)> sameTitle, bool newAreas)
    {
        var names = StringComparer.CurrentCultureIgnoreCase;
        var often = answers.Where((a, k) => a.List is not null && !(sameTitle.TryGetValue(list.Items[k].Id, out var x) && x.Older)).GroupBy(a => a.List!, names).Where(g => g.Count() >= 3).Select(g => g.Key).ToHashSet(names);
        return [.. list.Items.Select((i, k) =>
        {
            var a = answers[k];
            var shared = sameTitle.TryGetValue(i.Id, out var of);
            if (shared && of.Older) return new TidyProposed(i.Id, "done", "", Same: true);
            var title = a.Title != i.Title ? a.Title : null;
            // the newest of a title that comes back is not "done"; anything that comes back keeps a day
            var repeat = i.Repeats || (a.What == "done" && !shared) ? null : a.Repeat;
            var what = repeat is not null && a.What is "noday" or "done" ? "today" : a.What;
            var edit = new TidyEdit(title, Repeat: repeat);
            if (a.List is { } name && !i.Foreign)
            {
                var same = list.Areas.Where(x => names.Equals(x.Name, name)).ToArray();
                var to = same.Where(x => x.Household || !i.Household).OrderBy(x => x.Household).FirstOrDefault();
                if (to is not null) { if (to.Id != i.AreaId) edit = edit with { AreaSet = true, Area = to.Id }; }
                else if (same.Length == 0 && newAreas && often.Contains(name)) edit = edit with { AreaSet = true, NewArea = often.First(n => names.Equals(n, name)) };
            }
            return new TidyProposed(i.Id, what, a.Reason, edit.Empty ? null : edit);
        })];
    }
}
