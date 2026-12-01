using Base.Service;
using Base.Ui;
using Todo.Data;
using Todo.Logic;

namespace Todo.Components;

// STOPGAPS for the base (CODE-07, docs/ARCHITECTURE.md section 7): DayStrip, WeekSquares and TickRow are written like base parts (a struct or record per entry, text keys, no LINQ and no
// string built per row on the write path, no style attribute), so handing them over is a move, not a rewrite. The base chief chat is told; base takes them after the owner has
// seen its B2 draft. Their styles stand in Assets/app.css, marked the same way.

/// <summary>What todo writes in several places: a post form of one row (with the session's token), a hidden field, an item's id as an element id.</summary>
internal static class Bits
{
    private static readonly Attr DateTimeAttr = Attr.Of("datetime");

    public static void PostForm(ref Html h, string cls, string start, Guid id, string end)
    {
        h.Open(Tag.Form); h.Class(cls); h.Set(Attr.Method, "post"); h.SetUrl(Attr.Action, start, id, end);
        if (h.FormToken is { } token) Hidden(ref h, RequestChecks.TokenField, token);
    }

    public static void Hidden(ref Html h, string name, string value) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); }

    public static void Hidden(ref Html h, string name, Guid value) { h.Open(Tag.Input); h.Set(Attr.Type, "hidden"); h.Set(Attr.NameOf, name); h.SetValue(Attr.Value, value); }

    /// <summary>The id <c>item-&lt;id&gt;</c> of a row, so a redirect to <c>#item-&lt;id&gt;</c> keeps the place without script.</summary>
    public static void RowId(ref Html h, Guid id)
    {
        Span<char> buf = stackalloc char[41];
        "item-".AsSpan().CopyTo(buf);
        id.TryFormat(buf[5..], out var n);
        h.Set(Attr.Id, buf[..(5 + n)]);
    }

    /// <summary>How an item comes back, in words: "every 3 days", "7 days after the last time", "Mon, Thu", or "once".</summary>
    public static void Rule(ref Html h, Rule? rule)
    {
        if (rule is null) { h.T("rule.once"); return; }
        if (rule.Kind == "weekdays")
        {
            var first = true;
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

    public static readonly string[] WeekdayKeys = ["todo.wd.1", "todo.wd.2", "todo.wd.3", "todo.wd.4", "todo.wd.5", "todo.wd.6", "todo.wd.7"];
    public static readonly string[] MonthKeys = ["todo.mo.1", "todo.mo.2", "todo.mo.3", "todo.mo.4", "todo.mo.5", "todo.mo.6", "todo.mo.7", "todo.mo.8", "todo.mo.9", "todo.mo.10", "todo.mo.11", "todo.mo.12"];

    private static string Key(string kind, string unit) => (kind, unit) switch
    {
        ("after", "week") => "rule.after.week",
        ("after", "month") => "rule.after.month",
        ("after", _) => "rule.after.day",
        (_, "week") => "rule.every.week",
        (_, "month") => "rule.every.month",
        _ => "rule.every.day",
    };

    /// <summary>
    /// STOPGAP for the base (CODE-07, base 1.0.2 brings it to the writer): a day as B2 shows it, "Sun 22 Nov" (German "So, 22. Nov"), with the year only when it is not the year
    /// of <paramref name="today"/>; a <c>&lt;time&gt;</c> with the day in machine form. The words come from todo's own texts.
    /// </summary>
    public static void Day(ref Html h, DateOnly day, DateOnly today)
    {
        Span<char> iso = stackalloc char[10];
        day.TryFormat(iso, out _, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        h.Open(Tag.Time); h.Set(DateTimeAttr, iso);
        Span<char> n = stackalloc char[4];
        day.Day.TryFormat(n, out var len, default, System.Globalization.CultureInfo.InvariantCulture);
        var wd = h.Plain(WeekdayKeys[Recurrence.DayBit(day)]);
        var mo = h.Plain(MonthKeys[day.Month - 1]);
        if (day.Year == today.Year) h.T("todo.day", ("wd", wd), ("d", new string(n[..len])), ("mo", mo));
        else h.T("todo.day_year", ("wd", wd), ("d", new string(n[..len])), ("mo", mo), ("y", day.Year.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        h.Close(Tag.Time);
    }

    /// <summary>"household" or "mine", the last words of a row's second line.</summary>
    public static string Whose(bool household) { if (household) return "row.household"; return "row.mine"; }
}

/// <summary>
/// The week as a strip (B2): seven days, each a link to that day (<c>/?day=…</c>), the weekday, the date and up to three dots for the things due on it, today marked and the day shown
/// filled. A screen reader hears the day and the count. Without script it is plain links (PAGE-01).
/// </summary>
public sealed class DayStrip(StripDay[] days, string labelKey) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Nav); h.Class("day-strip"u8); h.AttrT(Attr.AriaLabel, labelKey);
        foreach (var d in days)
        {
            h.Open(Tag.A); h.Class("strip-day"u8);
            if (d.IsToday) h.Class("today"u8);
            if (d.IsShown) { h.Class("shown"u8); h.Set(Attr.AriaCurrent, "date"); }
            h.SetUrl(Attr.Href, "/?day=", Days.Text(d.Day));
            h.Open(Tag.Span); h.Class("strip-wd"u8); h.T(Bits.WeekdayKeys[Recurrence.DayBit(d.Day)]); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("strip-n"u8); h.Number(d.Day.Day); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("strip-dots"u8); h.Set(Attr.AriaHidden, "true");
            for (var k = 0; k < d.Due && k < 3; k++) { h.Open(Tag.I); h.Close(Tag.I); }
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("sr-only"u8); h.Plural("strip.due", d.Due); h.Close(Tag.Span);
            h.Close(Tag.A);
        }
        h.Close(Tag.Nav);
    }
}

/// <summary>
/// One row of Today (B2): a round tick at the left (a form post that makes a completion with an id the page made, then leads back here to <c>#item-&lt;id&gt;</c>), the title (a link to the
/// item), and a second line (late, or how it comes back, the area, household or mine). A done row is greyed, its tick filled; pressing it takes that completion back. The base's
/// <c>TickButton</c> posts only <c>done</c>; a completion needs its own id, so the row is a stopgap around the same button look (class <c>tick-button</c>).
/// </summary>
public sealed class TickRows(TodayRow[] rows, string next) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tick-rows"u8);
        foreach (var r in rows) Row(ref h, r, next);
        h.Close(Tag.Div);
    }

    public static void Row(ref Html h, TodayRow r, string next)
    {
        var item = r.Item;
        h.Open(Tag.Div); h.Class("tick-row"u8);
        if (r.Done is not null) h.Class("done"u8); else if (r.LateDays > 0) h.Class("late"u8);
        Bits.RowId(ref h, item.Id);

        if (r.Done is { } done) Bits.PostForm(ref h, "tick-form", "/completions/", done.Id, "/remove");
        else
        {
            Bits.PostForm(ref h, "tick-form", "/items/", item.Id, "/done");
            Bits.Hidden(ref h, "cid", Guid.CreateVersion7());
        }
        Bits.Hidden(ref h, "next", next);
        h.Open(Tag.Button); h.Class("tick-button"u8); if (r.Done is not null) h.Class("done"u8);
        h.Set(Attr.Type, "submit");
        var label = r.Done is null ? "row.tick" : "row.untick";
        h.AttrT(Attr.AriaLabel, label, ("title", item.Title)); h.AttrT(Attr.Title, label, ("title", item.Title));
        h.Set(Attr.AriaPressed, r.Done is null ? "false" : "true");
        Icon.Write(ref h, Ic.Check);
        h.Close(Tag.Button);
        h.Close(Tag.Form);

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
            if (r.LateDays > 0) h.Plural("row.late", r.LateDays); else Bits.Rule(ref h, item.Rule);
            if (item.AreaName is { } area) { h.Text(" · "); h.Text(area); }
            h.Text(" · "); h.T(Bits.Whose(item.Household));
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
