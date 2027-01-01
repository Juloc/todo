using System.Globalization;
using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// One fact of an item, as a small post sends it: <see cref="Field"/> is one of <see cref="Fields"/>. An empty <see cref="Value"/> empties the fact: no note, no day, no time, "once". A day is "yyyy-MM-dd", a time "HH:mm",
/// a repeat "once", "{n}-{unit}" or "{n}-week-{weekdays}" (<see cref="ChangeFact"/>); <see cref="Repeats"/> are the ones a list offers by name.
/// </summary>
public sealed record FactInput(Guid Id, string Field, string? Value)
{
    public static readonly string[] Fields = ["title", "note", "day", "time", "repeat"];
    public static readonly string[] Repeats = ["once", "1-day", "1-week", "2-week", "1-month", "12-month"];
}

/// <summary>
/// Changes one fact of an item through the form's one save (<see cref="Items.SaveAsync{T}"/>): the item is locked and read first and saved with the version just read, so two quick posts never answer 409. Whose it is and its area stay
/// (a person a private item is shared with may change its facts). Another person's private item and a step of a project are 404. A day of a chore is its first day (as <see cref="ItemDay"/>), and a chore has always one;
/// a day taken away takes the time with it, and a time on an item without a day sets today. A new repeat starts on the next due day (else today); "once" keeps the next due day as the day.
/// </summary>
[NoTool("the tools have update_item")]
public sealed class ChangeFact(Zones zones, TimeProvider time) : Service<FactInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(FactInput input)
    {
        var v = new Validator();
        v.OneOf("field", input.Field, FactInput.Fields);
        var value = input.Value ?? "";
        if (value.Length > 0 && input.Field switch
            {
                "day" => Days.Parse(value) is null,
                "time" => Clock(value) is null,
                "repeat" => !TryRepeat(value, out _, out _, out _),
                _ => false,
            }) v.Fail("value", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<FactInput> c)
    {
        var id = c.In.Id;
        if (await Family.LockAsync(c.Tx, c.UserId, id, c.Ct) is null || await ItemSnap.ReadAsync(c.Tx, c.UserId, id, c.Ct) is not { } was) return Error.NotFound();
        var input = new ItemInput(id, was.Version, was.Title, was.Note, was.Household, was.AreaId, was.Comes, was.N, was.Unit, was.Days, was.StartsOn, was.DueOn, was.Minutes, KeepWhose: true,
            Holds: was.Holds, Priority: was.Priority, MinPart: was.MinPart, Splittable: was.Splittable, NotBefore: was.NotBefore, NoReminder: was.NoReminder, DueTime: was.DueTime);
        var chore = was.Comes != "once";
        var value = c.In.Value ?? "";
        switch (c.In.Field)
        {
            case "title": input = input with { Title = value.ReplaceLineEndings(" ") }; break;
            case "note": input = input with { Note = value }; break;
            case "day":
                if (value.Length == 0)
                {
                    if (chore) return new Error(ErrorKind.Invalid, "invalid", "A repeating item has a day.", new Dictionary<string, string> { ["value"] = Validator.Required });
                    input = input with { DueOn = null, DueTime = null };
                }
                else input = chore ? input with { StartsOn = Days.Parse(value) } : input with { DueOn = Days.Parse(value) };
                break;
            case "time":
                input = input with { DueTime = value.Length == 0 ? null : Clock(value) };
                if (value.Length > 0 && !chore && input.DueOn is null) input = input with { DueOn = Days.Today(zones, c.Caller, time) };
                break;
            default:
                input = await RepeatAsync(c, was, input, value, zones, time);
                break;
        }
        // a task's "not before" never stays after its day (the form's rule)
        if (input.Comes == "once" && input.DueOn is { } due && input.NotBefore > due) input = input with { NotBefore = due };
        // only the field that changes is checked for its length: an imported title or note the form would refuse (the form counts some signs twice) stays as it is and does not block the other facts
        var check = input with { Title = c.In.Field == "title" ? input.Title : "-", Note = c.In.Field == "note" ? input.Note : "" };
        if (check.Check() is { } wrong) return wrong;
        return await Items.SaveAsync(c, input, zones, time);
    }

    /// <summary>The item with the repeat <paramref name="value"/> of <see cref="FactInput.Repeats"/>; also "Aufräumen" comes here.</summary>
    internal static async ValueTask<ItemInput> RepeatAsync<T>(Call<T> c, ItemSnap was, ItemInput input, string value, Zones zones, TimeProvider time)
    {
        var due = was.DueOn;
        if (was.Comes != "once")
        {
            var last = await c.Tx.QueryAsync("select max(done_on) filter (where source <> 'series'), max(due_on) from completion where item_id = $1",
                r => (Done: r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), Due: r.IsDBNull(1) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(1)), c.Ct, input.Id);
            var rule = new Rule(was.Comes, was.N ?? 1, was.Comes == "weekdays" ? "week" : was.Unit ?? "day", was.Days);
            due = was.StartsOn is { } s ? Recurrence.Next(rule, s, last[0].Done, last[0].Due) : null;
        }
        if (value is "" or "once")
            return was.Comes == "once" ? input : input with { Comes = "once", N = null, Unit = null, Days = 0, StartsOn = null, DueOn = due };
        if (!TryRepeat(value, out var n, out var unit, out var days)) return input;
        var start = due ?? Days.Today(zones, c.Caller, time);
        var comes = value.EndsWith(After, StringComparison.Ordinal) ? "after" : "every";
        if (days != 0 && unit == "month")
        {
            if (was.Comes == "every" && was.N == n && was.Days == days) return input;
            var now = Days.Today(zones, c.Caller, time);
            var from = start < now ? now : start;
            var (nth, weekday) = Recurrence.NthOf(new Rule("every", 1, "month", days))!.Value;
            var on = Recurrence.NthWeekday(from, nth, weekday);
            return input with { Comes = "every", N = n, Unit = unit, Days = days, StartsOn = on < from ? Recurrence.NthWeekday(from.AddMonths(1), nth, weekday) : on, DueOn = null };
        }
        if (days != 0)
        {
            if (was.Comes == "weekdays" && was.N == n && was.Days == days) return input;
            // the rhythm starts on the first chosen weekday from today (or the later day it had): else "every 3 weeks" of a late Sunday would skip two weeks
            var today = Days.Today(zones, c.Caller, time);
            var first = start < today ? today : start;
            while ((days & (1 << Recurrence.DayBit(first))) == 0) first = first.AddDays(1);
            return input with { Comes = "weekdays", N = n, Unit = "week", Days = days, StartsOn = first, DueOn = null };
        }
        if (was.Comes == comes && was.N == n && was.Unit == unit && was.Days == 0) return input;
        return input with { Comes = comes, N = n, Unit = unit, Days = 0, StartsOn = start, DueOn = null };
    }

    internal const string After = "-after";

    /// <summary>A repeat as it is posted: "once", "{n}-{unit}" (every n days, weeks or months) or "{n}-week-{mask}" (on these weekdays, Monday = 1 … Sunday = 64), "{n}-month-{code}" (<see cref="Recurrence.NthCode(DateOnly)"/>); "-after" at the end counts from the last time.</summary>
    internal static bool TryRepeat(string value, out int n, out string unit, out int days)
    {
        (n, unit, days) = (0, "", 0);
        if (value is "once") return true;
        if (value.EndsWith(After, StringComparison.Ordinal)) value = value[..^After.Length];
        var parts = value.Split('-');
        if (parts.Length is < 2 or > 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out n) || n is < 1 or > 365 || parts[1] is not ("day" or "week" or "month")) return false;
        unit = parts[1];
        return parts.Length == 2 || (unit != "day" && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out days) && days is > 0 and < 128
            && (unit == "week" || Recurrence.NthOf(new Rule("every", 1, "month", days)) is not null));
    }

    private static TimeOnly? Clock(string value) => TimeOnly.TryParseExact(value, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
}
