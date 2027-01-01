using System.Globalization;
using Base.Ui;
using Todo.Data;
using Todo.Logic;

namespace Todo.Components;

/// <summary>
/// The one part a repeat is set with, wherever it is chosen (the task window, a card of "Aufräumen"): never or repeats; "Alle [n] Tage | Wochen | Monate | Jahre", with weeks the weekdays, with months the day of the month or the n-th weekday of
/// <paramref name="day"/>; counted in the calendar or from the last time; and one field to write it into, read by the quick entry (<c>p/Rhythm.js</c> asks <c>/repeat/read</c> and fills the line). <paramref name="suffix"/> keeps the fields of several apart.
/// </summary>
internal sealed class RhythmFields(TextSet texts, FormState state, string suffix, Rule? rule, DateOnly day, bool mayOnce = true, bool sayFirst = false) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/Rhythm.js");
        var line = Rhythm.Of(rule);
        var days = state.Entered ? [.. state.Values("wd" + suffix).Select(x => int.TryParse(x, out var v) ? v : 0)] : Enumerable.Range(1, 7).Where(d => (line.Days & (1 << (d - 1))) != 0).ToArray();
        var code = line.Month > 0 ? line.Month : Recurrence.NthCode(day);
        var say = new El(Tag.Div,
            new FormControl("say" + suffix, "win.say", state, maxLength: 80).Placeholder("win.say_ph").Hints("off").InputClass("say-rhythm"),
            new El(Tag.Small, new Text("")).Set(Attr.Data("said"), ""));
        List<IComponent> row =
        [
            new FormControl("n" + suffix, "win.every", state, ControlKind.Number, start: line.N.ToString(CultureInfo.InvariantCulture)).Range("1", "365").Steps(),
            new FormSegmented("unit" + suffix, "form.unit", state, [new("day", "form.unit.day"), new("week", "form.unit.week"), new("month", "form.unit.month"), new("year", "form.unit.year")], line.Unit),
            new ShownWhen(state, "unit" + suffix, ["week"], new WeekdayChips("wd" + suffix, "win.on_days", days) { State = state }),
            new ShownWhen(state, "unit" + suffix, ["month"], new FormSegmented("month" + suffix, "win.month_on", state,
                [new Choice("0", "", Text: RhythmWords.MonthDay(texts, day)), new Choice(code.ToString(CultureInfo.InvariantCulture), "", Text: RhythmWords.Nth(texts, code))], line.Month.ToString(CultureInfo.InvariantCulture))),
            new ChoiceTiles("from" + suffix, "win.from", state, [new Tile("every", "win.from.every"), new Tile("after", "win.from.after")], line.FromLast ? "after" : "every"),
        ];
        var repeats = new El(Tag.Div, [.. sayFirst ? [say, .. row] : (IComponent[])[.. row, say]]).Class("stack");
        List<IComponent> all = [];
        if (mayOnce) all.Add(new FormSegmented("repeat" + suffix, "win.f.repeat", state, [new("once", "win.never"), new("own", "win.repeats")], line.Repeats ? "own" : "once"));
        all.Add(mayOnce ? new ShownWhen(state, "repeat" + suffix, ["own"], repeats) : repeats);
        new El(Tag.Div, [.. all]).Class("stack").Set(Attr.Data("rhythm"), suffix).Write(ref h);
    }

    /// <summary>The line as a post of these fields says it.</summary>
    public static Rhythm.Line Posted(FormData form, string suffix)
    {
        var days = 0;
        foreach (var posted in form.GetAll("wd" + suffix))
            if (int.TryParse(posted, NumberStyles.None, CultureInfo.InvariantCulture, out var d) && d is >= 1 and <= 7) days |= 1 << (d - 1);
        var n = int.TryParse(form.Get("n" + suffix), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 1;
        var unit = form.Get("unit" + suffix) is "day" or "week" or "month" or "year" ? form.Get("unit" + suffix) : "week";
        var month = int.TryParse(form.Get("month" + suffix), NumberStyles.None, CultureInfo.InvariantCulture, out var m) && Recurrence.NthOf(new Rule("every", 1, "month", m)) is not null ? m : 0;
        return new Rhythm.Line(form.Get("repeat" + suffix) == "own", n, unit, days, unit == "month" ? month : 0, form.Get("from" + suffix) == "after");
    }
}
