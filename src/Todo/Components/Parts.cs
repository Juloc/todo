using Base.Service;
using Base.Ui;
using Todo.Data;
using Todo.Logic;

namespace Todo.Components;

// STOPGAP for the base (CODE-07, docs/ARCHITECTURE.md section 7): WeekSquares is written like a base part (a struct or record per entry, text keys, no LINQ and no string built per row on the write path, no style attribute), so handing it over is a move,
// not a rewrite. The base has YearGrid (five shades of one colour, no legend); WeekSquares paints the tone of WHO did it most that week and names each person, so it stays until the base grows tones. Its styles stand in Assets/app.css, marked the same way.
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
/// One row of Today: the base's <c>TickButton</c> at the left (a post that makes a completion with an id the page made, then leads back here to <c>#item-&lt;id&gt;</c>), the title (a link to the
/// item), and a second line (late, or how it comes back, the area, household or mine, and whose turn it is when it is given to a person or rotates). A done row is greyed, its tick filled; pressing it takes that completion back.
/// </summary>
public sealed class TickRows(TodayRow[] rows, string next, Guid me = default) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tick-rows"u8);
        foreach (var r in rows) Row(ref h, r, next, me);
        h.Close(Tag.Div);
    }

    public static void Row(ref Html h, TodayRow r, string next, Guid me = default)
    {
        var item = r.Item;
        h.Open(Tag.Div); h.Class("tick-row"u8);
        if (r.Done is not null) h.Class("done"u8); else if (r.LateDays > 0) h.Class("late"u8);
        Bits.RowId(ref h, item.Id);

        // base 1.0.2's TickButton: the label names the row, a done row posts to its own remove (the filled box); cid and next travel with the post
        (string Name, string Value)[] title = [("title", item.Title)];
        if (r.Done is { } done) TickButton.Write(ref h, "", true, "row.untick", "/completions/" + done.Id.ToString("D") + "/remove", title, [("next", next)]);
        else TickButton.Write(ref h, "/items/" + item.Id.ToString("D") + "/done", false, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)]);

        h.Open(Tag.A); h.Class("tick-main"u8); h.SetUrl(Attr.Href, "/items/", item.Id);
        h.Open(Tag.Span); h.Class("tick-title"u8); h.Text(item.Title); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("tick-sub"u8);
        if (r.Done is { } d)
        {
            if (d.DoneByName is { } name) h.T("row.done_by", "name", name); else h.T("row.done_gone");
            if (d.Source == "tap") { h.Text(" · "); h.Clock(d.DoneAt); }
            else { h.Text(" · "); h.T("row.entered"); }
        }
        else
        {
            if (item.Time is { } at) { Bits.Time(ref h, at); h.Text(" · "); }
            if (r.LateDays > 0) h.Plural("row.late", r.LateDays); else if (item.Under is { } project) h.T("row.step_of", "title", project); else Bits.Rule(ref h, item.Rule);
            if (item.AreaName is { } area) { h.Text(" · "); h.Text(area); }
            h.Text(" · "); h.T(Bits.Whose(item.Household));
            if (r.ForName is { } who) { h.Text(" · "); if (r.ForId == me) h.T("row.your_turn"); else h.T("row.for", "name", who); }
        }
        h.Close(Tag.Span);
        h.Close(Tag.A);
        h.Close(Tag.Div);
    }
}

/// <summary>
/// The last 52 weeks as squares (B2): one square per week, the oldest first, filled in the tone of who did it most that week; the months under them; a legend per person; for a
/// screen reader a sentence and a hidden table of the weeks it was done. Tones come from tokens and differ in lightness, not only in hue (app.css).
/// </summary>
public sealed class WeekSquares(WeekSquare[] weeks, LegendEntry[] legend) : IComponent
{
    public void Write(ref Html h)
    {
        var done = 0;
        foreach (var w in weeks) if (w.Tone > 0) done++;
        h.Open(Tag.Div); h.Class("week-squares"u8); h.Set(Attr.Role, "img"); h.AttrT(Attr.AriaLabel, "year.label", ("n", done), ("of", weeks.Length));
        foreach (var w in weeks)
        {
            h.Open(Tag.Span); h.Class("wk"u8);
            h.Class(w.Tone switch { 1 => "t1", 2 => "t2", 3 => "t3", _ => "t0" });
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);

        h.Open(Tag.Div); h.Class("week-months"u8); h.Set(Attr.AriaHidden, "true");
        for (var q = 0; q < 4; q++) { h.Open(Tag.Span); h.T(Bits.MonthKeys[weeks[q * 13].Monday.Month - 1]); h.Close(Tag.Span); }
        h.Open(Tag.Span); h.T("year.now"); h.Close(Tag.Span);
        h.Close(Tag.Div);

        h.Open(Tag.Ul); h.Class("week-legend"u8);
        foreach (var p in legend)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Span); h.Class("wk"u8); h.Class(p.Tone switch { 1 => "t1", 2 => "t2", _ => "t3" }); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Span);
            if (p.Others) h.T("year.others"); else if (p.Name is { } name) h.Text(name); else h.T("year.gone");
            h.Text(" · "); h.Plural("year.times", p.Times);
            h.Close(Tag.Li);
        }
        h.Open(Tag.Li); h.Class("muted"u8);
        h.Open(Tag.Span); h.Class("wk"u8); h.Class("t0"u8); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Span);
        h.T("year.not_done");
        h.Close(Tag.Li);
        h.Close(Tag.Ul);
    }
}

/// <summary>
/// STOPGAP for the base (CODE-07): a help tooltip behind an (i) button, for what a field would otherwise explain in a line of its own (UI rulebook D7). A popover of the platform: it opens on a press (also without script),
/// closes on a press elsewhere or Esc, and is placed under the button (styles in Assets/app.css). Told to the base chief chat as a missing part.
/// </summary>
internal sealed class InfoTip(string id, string textKey) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Button); h.Class("btn"u8); h.Class("ghost"u8); h.Class("icon-only"u8); h.Class("info-tip-btn"u8); h.Set(Attr.Type, "button");
        h.Set(Attr.PopoverTarget, id); h.AttrT(Attr.AriaLabel, "tip.label"); h.AttrT(Attr.Title, "tip.label");
        Icon.Write(ref h, Ic.Info);
        h.Close(Tag.Button);
        h.Open(Tag.Div); h.Class("info-tip"u8); h.Set(Attr.Id, id); h.Set(Attr.Popover, ""); h.Set(Attr.Role, "tooltip");
        h.T(textKey);
        h.Close(Tag.Div);
    }
}
