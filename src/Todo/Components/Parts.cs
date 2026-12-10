using Base.Service;
using Base.Ui;
using Todo.Data;
using Todo.Logic;

namespace Todo.Components;

// STOPGAP for the base (CODE-07): MonthSquares is written like a base part (text keys, no style attribute), so handing it over is a move, not a rewrite. Its styles stand in Assets/app.css, marked the same way.
// The week strip is the base's WeekStrip now (TodayPage); TickRows and the short date were stopgaps too, and todo switched to TickButton and h.ShortDate with base 1.0.2.

/// <summary>What todo writes in several places: an item's id as an element id, how an item comes back in words.</summary>
internal static class Bits
{
    /// <summary>The id <c>item-&lt;id&gt;</c> of a row, so a redirect to <c>#item-&lt;id&gt;</c> keeps the place without script.</summary>
    public static void RowId(ref Html h, Guid id)
    {
        Span<char> buf = stackalloc char[41];
        "item-".AsSpan().CopyTo(buf);
        id.TryFormat(buf[5..], out var n);
        h.Set(Attr.Id, buf[..(5 + n)]);
    }

    /// <summary>How an item comes back, in words: "every 3 days", "7 days after the last time", "Every Mon, Thu", or "once".</summary>
    public static void Rule(ref Html h, Rule? rule)
    {
        if (rule is null) { h.T("rule.once"); return; }
        if (rule.Kind == "weekdays")
        {
            var first = true;
            if (rule.N <= 1) { h.T("rule.each"); h.Text(" "); }
            for (var d = 0; d < 7; d++)
            {
                if ((rule.Days & (1 << d)) == 0) continue;
                if (!first) h.Text(", ");
                h.T(WeekdayKeys[d]);
                first = false;
            }
            if (rule.N > 1) { h.Text(" · "); h.Plural("rule.weeks", rule.N); }
            return;
        }
        h.Plural(Key(rule.Kind, rule.Unit), rule.N);
    }

    public static readonly string[] WeekdayKeys = ["fmt.weekday.1", "fmt.weekday.2", "fmt.weekday.3", "fmt.weekday.4", "fmt.weekday.5", "fmt.weekday.6", "fmt.weekday.7"];
    public static readonly string[] MonthKeys = ["fmt.month.1", "fmt.month.2", "fmt.month.3", "fmt.month.4", "fmt.month.5", "fmt.month.6", "fmt.month.7", "fmt.month.8", "fmt.month.9", "fmt.month.10", "fmt.month.11", "fmt.month.12"];

    private static string Key(string kind, string unit) => (kind, unit) switch
    {
        ("after", "week") => "rule.after.week",
        ("after", "month") => "rule.after.month",
        ("after", _) => "rule.after.day",
        (_, "week") => "rule.every.week",
        (_, "month") => "rule.every.month",
        _ => "rule.every.day",
    };

    /// <summary>The time of day as 24-hour words ("18:00"): the same in both languages.</summary>
    public static void Time(ref Html h, TimeOnly time)
    {
        Span<char> buf = stackalloc char[5];
        time.TryFormat(buf, out var n, "HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        h.Text(buf[..n]);
    }

    /// <summary>"household" or "mine", the last words of a row's second line.</summary>
    public static string Whose(bool household) { if (household) return "row.household"; return "row.mine"; }
}

/// <summary>
/// The twelve months of a chore as squares (the owner's mockup, 2026-12-09): one square per month, the oldest first; a month it was done in is graphite with the first letter of who did it most, a month it was not is a light square.
/// No colour for a person (UI rule A1): the initial says who. The months are named under the squares; for a screen reader a sentence. Styles in Assets/app.css, marked for the base.
/// </summary>
public sealed class MonthSquares(MonthSquare[] months) : IComponent
{
    private static readonly string[] Letters = ["year.m1", "year.m2", "year.m3", "year.m4", "year.m5", "year.m6", "year.m7", "year.m8", "year.m9", "year.m10", "year.m11", "year.m12"];

    public void Write(ref Html h)
    {
        var done = 0;
        foreach (var m in months) if (m.Times > 0) done++;
        h.Open(Tag.Div); h.Class("month-squares"u8); h.Set(Attr.Role, "img"); h.AttrT(Attr.AriaLabel, "year.months_label", ("n", done));
        foreach (var m in months)
        {
            h.Open(Tag.Span); h.Class("ms"u8); if (m.Times > 0) h.Class("on"u8);
            if (m.Who is { Length: > 0 } who) h.Text(char.ToUpperInvariant(who[0]).ToString());
            h.Close(Tag.Span);
        }
        foreach (var m in months) { h.Open(Tag.Span); h.Class("mn"u8); h.Set(Attr.AriaHidden, "true"); h.T(Letters[m.Month.Month - 1]); h.Close(Tag.Span); }
        h.Close(Tag.Div);
    }
}

/// <summary>The line under a rotating chore on the family page: whose turn it is, who is skipped for being away, who did it last and how long ago (docs/ARCHITECTURE.md, section 3).</summary>
internal sealed class RotationLine(Todo.Services.RotationRow row, DateOnly today) : IComponent
{
    public void Write(ref Html h)
    {
        h.T("rota.next", [("name", row.Next)]);
        if (row.SkippedName is { } skipped) { h.Text(" · "); h.T("rota.away", [("name", skipped)]); }
        if (row.LastBy is not { } by) { h.Text(" · "); h.T("rota.never"); return; }
        h.Text(" · "); h.T("rota.last", [("name", by)]);
        if (row.LastOn is not { } on) return;
        h.Text(", ");
        var ago = today.DayNumber - on.DayNumber;
        if (ago <= 0) h.T("item.today"); else if (ago == 1) h.T("item.yesterday"); else h.Plural("item.ago", ago);
    }
}

/// <summary>
/// UI-RULES D7 (owner, 2026-12-09): no help line under a field. What a line would explain stands in the (i) beside the control, in the base's <see cref="InfoTip"/> (a popover, works without script). A field and its tip are one row.
/// </summary>
internal static class Tip
{
    /// <summary>The control with its tip beside it on one row; <paramref name="id"/> is unique on the page.</summary>
    public static IComponent Beside(IComponent control, string id, string textKey) => new El(Tag.Div, new El(Tag.Div, control).Class("grow"), new InfoTip(id, textKey)).Class("cluster").Class("tip-row");

    /// <summary>The tip of a card or a list alone, on a row of its own, with the links that belong to it.</summary>
    public static IComponent Alone(string id, string textKey, params IComponent[] more) => new El(Tag.Div, [new InfoTip(id, textKey), .. more]).Class("cluster");
}
