using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// What the task's window posts, new and changed alike: every field as it stands, already read from text (<c>TaskForm.Read</c>). <see cref="Bad"/> names the fields whose text was no day, time or number.
/// <see cref="StartWho"/>, <see cref="StartArea"/> and <see cref="StartDay"/> are what the window of a new task opened with: a field left like that lets the words of the title speak (docs/DECISIONS.md, 2026-12-28).
/// <see cref="Was"/> is the day the window showed for a repeating task: the same day keeps its rhythm's first day.
/// </summary>
public sealed record TaskInput(
    Guid? Id, int Version, string Title, string Note, bool Star, string Kind, DateOnly? Due, TimeOnly? Time, DateOnly? Was,
    string Repeat, int? Every, string Unit, int WeekDays, bool After,
    string Who, Guid? Assignee, Guid[]? Share, Guid[] Rota,
    Guid? AreaId, string NewArea, Guid[] Labels, string NewLabel,
    int? Minutes, int Priority, int? MinPart, DateOnly? NotBefore, bool Splittable, bool NoReminder, string[] Steps,
    string[] Bad, string StartWho = "", Guid? StartArea = null, DateOnly? StartDay = null,
    int Month = 0, string Say = "", bool Wrote = false)
{
    public const int LineMax = 400;
    public const int AreaNameMax = 60;

    /// <summary>A new task reads its title as a line of capture, which holds more than the title it becomes.</summary>
    public Error? Check()
    {
        var v = new Validator();
        v.Text("title", Title, Id is null ? LineMax : 200);
        v.OptionalText("note", Note, 2000, multiline: true);
        if (NewArea.Length > 0) v.Text("newarea", NewArea, AreaNameMax);
        if (NewLabel.Length > 0 && (NewLabel.Length > SaveLabel.NameMax || "@+#!".Contains(NewLabel[0]))) v.Fail("newlabel", Validator.NotValid);
        foreach (var name in Bad) v.Fail(name, Validator.NotValid);
        // a year is twelve months, so the most are 30 years
        if (Repeat == "own" && (Every is not (>= 1 and <= 365) || (Unit == "year" && Every > 30))) v.Fail("n", Validator.OutOfRange);
        if (Steps.Length > ReadItem.LineCap || Steps.Any(s => s.Length > 200)) v.Fail("steps", Validator.OutOfRange);
        return v.Error;
    }
}

/// <summary>
/// Saves the task's window, new or changed, in one transaction: the title of a new task read for its words (chosen fields win), a new area or label made with it, then the one save of an item (<see cref="Items.SaveAsync{T}"/>:
/// the same rights, the same version) and its labels. Errors are named by the window's fields.
/// </summary>
[NoTool("the page's window; a tool uses add_item, capture_item and update_item")]
public sealed class SaveTask(Zones zones, TimeProvider time) : Service<TaskInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(TaskInput input) => input.Check();

    protected override async ValueTask<Result<Guid>> Run(Call<TaskInput> c)
    {
        var t = c.In;
        var today = Days.Today(zones, c.Caller, time);
        ItemSnap? was = null;
        if (t.Id is { } known && (was = await ItemSnap.ReadAsync(c.Tx, c.UserId, known, c.Ct)) is null) return Error.NotFound();

        var title = t.Title.ReplaceLineEndings(" ").Trim();
        var labels = t.Labels;
        var priority = t.Star ? 1 : t.Priority == 1 ? 2 : t.Priority;
        var (area, due, at, minutes, assignee) = (t.AreaId, t.Due, t.Time, t.Minutes, t.Assignee);
        var who = ForWhom.Parse(t.Who, chore: true);
        CaptureRepeat? said = null;
        if (t.Id is null)
        {
            // the words of the title speak where a field still is as the window opened
            var words = await CaptureMake.WordsAsync(c.Tx, c.UserId, c.Ct);
            var start = ForWhom.Parse(t.StartWho, chore: false);
            var got = CaptureMake.Read(new CaptureInput(title, Day: t.Due == t.StartDay ? null : t.Due, Time: t.Time, Area: t.StartArea, Person: start is { Assignee: { } p } ? p : null, ColumnDay: t.StartDay,
                Household: start is { Household: true, Assignee: null }), c.UserId, today, words);
            title = got.Title;
            if (t.AreaId == t.StartArea) area = got.AreaId ?? t.StartArea;
            due = t.Due != t.StartDay ? t.Due : got.Day;
            at = got.Time;
            said = t.Repeat == "once" ? got.Repeat : null;
            minutes ??= got.Minutes;
            if (!t.Star && t.Priority == 2) priority = got.Priority ?? 2;
            if (got.LabelIds is { } named) labels = [.. labels.Union(named)];
            if (got.PersonId is { } person && t.Who == t.StartWho) who = new ForWhom(true, person, false);
        }

        // ---- the rhythm and the day ----
        // the written field wins where no script put it into the line
        if (t.Say.Trim() is { Length: > 0 } written)
        {
            if (Rhythm.Read(written, today) is not var (line, from, left) || left.Length > 0) return Field("say");
            t = t with { Repeat = "own", Every = line.N, Unit = line.Unit, WeekDays = line.Days, After = false, Month = line.Month };
            (said, due) = (null, from ?? due);
        }
        var (comes, n, unit, days) = ("once", (int?)null, (string?)null, 0);
        var spoken = false;
        if (said is { } r) (comes, n, unit, days, spoken) = (r.Comes, r.N, r.Unit, r.Days, true);
        else if (t.Repeat == "own" && t.Unit == "month" && t.Month > 0) (comes, n, unit, days) = ("every", t.Every, "month", t.Month);
        else if (t.Repeat == "own")
        {
            (n, unit) = t.Unit == "year" ? (t.Every * 12, "month") : (t.Every, t.Unit);
            if (t.Unit == "week" && t.WeekDays != 0) (comes, days) = ("weekdays", t.WeekDays);
            else comes = t.After ? "after" : "every";
        }
        else if (t.Repeat != "once")
        {
            if (!ChangeFact.TryRepeat(t.Repeat, out var count, out var span, out _)) return Field("repeat");
            (comes, n, unit) = ("every", count, span);
        }
        DateOnly? starts = null;
        if (comes == "once") { if (at is not null && due is null) due = today; }
        else
        {
            var same = was is not null && was.Comes == comes && (was.N ?? 1) == n && (comes == "weekdays" ? was.Days == days : was.Unit == unit && was.Days == days);
            var moved = was is null || was.StartsOn is null || due != t.Was;
            var first = due ?? (spoken ? null : was?.StartsOn) ?? today;
            if (same && !moved) starts = was!.StartsOn;
            else if (comes == "every" && days != 0)
            {
                var (nth, weekday) = Recurrence.NthOf(new Rule(comes, n ?? 1, "month", days))!.Value;
                if (first < today) first = today;
                var on = Recurrence.NthWeekday(first, nth, weekday);
                starts = on < first ? Recurrence.NthWeekday(first.AddMonths(1), nth, weekday) : on;
            }
            else if (days != 0 && (!same || moved))
            {
                if (first < today) first = today;
                while ((days & (1 << Recurrence.DayBit(first))) == 0) first = first.AddDays(1);
                starts = first;
            }
            else starts = first;
            due = null;
        }

        // ---- the kind ----
        var holds = t.Kind switch { "project" => "project", "list" => "checklist", _ => t.Steps.Length > 0 ? "checklist" : null };

        // ---- whose and where ----
        var foreign = was is not null && !was.Household && !(await c.Tx.QueryAsync("select owner_id = $2 from item where id = $1", x => x.GetBoolean(0), c.Ct, t.Id!.Value, c.UserId))[0];
        // a person a private item is shared with gets no choice of whose it is: only a forged one is posted, and the save refuses it
        var household = who?.Household ?? (!foreign && (was?.Household ?? false));
        ItemWho? people = null;
        if (foreign) people = new ItemWho(null, assignee, []);
        else if (who is { } w) people = new ItemWho(!w.Household && t.Share is not null ? t.Share : null, w.Assignee, w.Rota && comes != "once" ? t.Rota : []);

        if (t.NewArea.Trim() is { Length: > 0 } fresh && !foreign)
        {
            object? owner = household ? null : c.UserId;
            var taken = await c.Tx.QueryAsync("select id from area where coalesce(owner_id, '00000000-0000-0000-0000-000000000000') = coalesce($1::uuid, '00000000-0000-0000-0000-000000000000') and lower(name) = lower($2)", x => x.GetGuid(0), c.Ct, owner, fresh);
            area = taken.Count > 0 ? taken[0] : await SaveArea.InsertAsync(c.Tx, owner, fresh, "folder", null, c.Ct);      // an area of that name is the one meant
        }
        if (t.NewLabel.Trim() is { Length: > 0 } tag)
        {
            var made = await SaveLabel.MakeAsync(c.Tx, household ? null : c.UserId, tag, labels.Length % SaveLabel.Colours, c.Ct);
            if (!made.Ok) return Field("newlabel", "taken");
            labels = [.. labels, made.Value];
        }

        var item = new ItemInput(t.Id, t.Version, title, t.Note, household, area, comes, n, unit, days, starts, due, minutes, people,
            KeepWhose: foreign && !household, Holds: holds, Priority: priority, MinPart: t.MinPart, Splittable: t.Splittable, NotBefore: t.NotBefore, NoReminder: t.NoReminder, DueTime: at,
            NewLines: t.Steps.Length > 0 ? t.Steps : null);
        if (item.Check() is { } wrong) return AtFields(wrong);
        var saved = await Items.SaveAsync(c, item, zones, time);
        if (!saved.Ok) return AtFields(saved.Error!);
        var had = was is null ? 0 : (await c.Tx.QueryAsync("select count(*)::int from item_label where item_id = $1", x => x.GetInt32(0), c.Ct, saved.Value))[0];
        if ((labels.Length > 0 || had > 0) && await Labels.SetAsync(c.Tx, c.UserId, saved.Value, labels, c.Ct) is { } problem) return AtFields(problem);
        return saved;
    }

    private static Error Field(string name, string code = "invalid") => new(ErrorKind.Invalid, "invalid", "A field is not valid.", new Dictionary<string, string> { [name] = code });

    /// <summary>The names of the service's fields as the window has them.</summary>
    private static Error AtFields(Error e)
    {
        if (e.Fields is not { Count: > 0 } fields) return e;
        var named = new Dictionary<string, string>(fields.Count);
        foreach (var (name, code) in fields)
            named[name switch { "comes" or "unit" or "days" => "repeat", "holds" => code == "not_empty" ? "kind" : "repeat", "lines" => "steps", "assignee" => "who", _ => name }] = code;
        return new Error(e.Kind, e.Code, e.Message, named);
    }
}
