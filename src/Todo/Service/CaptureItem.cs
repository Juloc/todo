using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// What the capture field posts: one line (docs/DECISIONS.md, 2026-12-04; <see cref="Capture"/>). <paramref name="Day"/> and <paramref name="Time"/> are chosen beside the text and replace what the words say (the words are still taken out of the title);
/// a time without any day means today. <paramref name="NoDay"/> and <paramref name="NoTime"/> say that a field was cleared by hand, which wins over the words too (a cleared day takes the words' time with it, a line with a repeat keeps its first day).
/// <paramref name="Area"/>, <paramref name="Person"/>, <paramref name="Household"/> and <paramref name="ColumnDay"/> come from the column whose "+" was pressed: the words of the line win over them. The writer's own column (<paramref name="Person"/> is the writer)
/// makes a private item like any capture; the column "Haushalt" makes a household item given to nobody.
/// </summary>
public sealed record CaptureInput(string Text, DateOnly? Day = null, TimeOnly? Time = null, Guid? Area = null, Guid? Person = null, DateOnly? ColumnDay = null, bool Household = false, bool NoDay = false, bool NoTime = false);

/// <summary>
/// The one way a captured line becomes an item, shared by <see cref="CaptureItem"/> (one line) and <see cref="CaptureLines"/> (several lines in one transaction): what the person may name, the item the line says, and its insert.
/// </summary>
internal static class CaptureMake
{
    /// <summary>The areas, people and labels the caller may name in a line (the same sets the quick-add sheet highlights).</summary>
    public static async ValueTask<CaptureWords> WordsAsync(ISqlRead sql, Guid userId, CancellationToken ct)
    {
        var areas = await sql.QueryAsync($"select a.id, a.name, a.owner_id is null from area a where {Visible.Area} order by a.id", r => new CaptureArea(r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), ct, userId);
        var people = await sql.QueryAsync($"select u.id, u.name from users u where {Family.Person} order by u.id", r => new CapturePerson(r.GetGuid(0), r.GetString(1)), ct);
        var labels = await sql.QueryAsync($"select l.id, l.name from label l where {Visible.Label} order by l.id", r => new CaptureLabel(r.GetGuid(0), r.GetString(1)), ct, userId);
        return new CaptureWords([.. areas], [.. people], [.. labels]);
    }

    /// <summary>The line parsed and completed with what was chosen beside it: a chosen day or time (or a cleared one) wins over the words, the column's day, area and person only fill what the words leave out.</summary>
    public static Captured Read(CaptureInput chosen, Guid me, DateOnly today, CaptureWords words)
    {
        // in the column of the household or of another person only a household area counts, as with a person named: a private one stays in the title
        var other = chosen.Person != me && words.People.Any(p => p.Id == chosen.Person) ? chosen.Person : null;
        var got = Capture.Parse(chosen.Text, today, chosen.Household || other is not null ? [.. words.Areas.Where(a => a.Household)] : words.Areas, words.People, words.Labels);
        var person = got.PersonId ?? other;
        var area = got.AreaId ?? (words.Areas.Any(a => a.Id == chosen.Area && ((person is null && !chosen.Household) || a.Household)) ? chosen.Area : null);
        var repeats = got.Repeat is not null;
        var noDay = chosen.NoDay && !repeats;
        var time = chosen.NoTime ? null : chosen.Time ?? (noDay ? null : got.Time);
        var day = noDay ? chosen.Day : chosen.Day ?? got.Day ?? chosen.ColumnDay;
        if (time is not null && day is null && !repeats) day = today;
        return got with { AreaId = area, PersonId = person, Day = day, Time = time };
    }

    /// <summary>The item a parsed line says: a repeat makes it a chore (its first day is the day named, else today), else a task due on the day named; private to the writer unless a person is named (or <paramref name="household"/> says it is the household's).</summary>
    public static ItemInput ItemOf(Captured got, bool household = false)
    {
        var rep = got.Repeat;
        return new ItemInput(null, 0, got.Title, "", household || got.PersonId is not null, got.AreaId, rep?.Comes ?? "once", rep?.N, rep?.Unit, rep?.Days ?? 0, rep is null ? null : got.Day, rep is null ? got.Day : null, got.Minutes,
            got.PersonId is { } who ? new ItemWho(null, who, []) : null, Priority: got.Priority ?? 2, DueTime: got.Time);
    }

    /// <summary>Makes the item (and sets its labels) in the call's transaction; an error leaves the caller to roll back.</summary>
    public static async ValueTask<Result<Guid>> InsertAsync<T>(Call<T> c, Captured got, Zones zones, TimeProvider time, bool household = false)
    {
        var item = ItemOf(got, household);
        if (item.Check() is { } wrong) return wrong;
        var made = await Items.CreateAsync(c, item, zones, time);
        if (made.Ok && got.LabelIds is { Length: > 0 } ids && await Labels.SetAsync(c.Tx, c.UserId, made.Value, ids, c.Ct) is { } problem) return problem;
        return made;
    }
}

/// <summary>
/// Makes an item from one line of quick capture: <see cref="Capture.Parse"/> reads <c>#area</c> (an area the person may use), <c>@label</c> (labels the person may use), <c>+person</c> (or the old <c>@person</c>: the item is then the household's and given to that person),
/// <c>!1</c> to <c>!3</c> (the priority), a size, and a day word, a time of day and a repeat (a repeat makes a chore); the rest is the title. Without <c>@</c> the item is private to the writer, as an item an agent makes. Returns the new item's id.
/// </summary>
[Tool(Main = true)]
public sealed class CaptureItem(Zones zones, TimeProvider time) : ToolWrite<CaptureInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { Undo = typeof(UndoAddItem), GoesOut = false };

    protected override Error? Validate(CaptureInput input)
    {
        var v = new Validator();
        v.Text("text", input.Text, 400);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Write(Call<CaptureInput> c)
    {
        var words = await CaptureMake.WordsAsync(c.Tx, c.UserId, c.Ct);
        var got = CaptureMake.Read(c.In, c.UserId, Days.Today(zones, c.Caller, time), words);
        var made = await CaptureMake.InsertAsync(c, got, zones, time, c.In.Household);
        if (made.Ok) await Items.RecordedAsync(c, made.Value, got.Title);
        return made;
    }
}
