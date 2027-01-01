using Base.Service;
using Base.Ui;
using Todo.Data;
using Todo.Logic;

namespace Todo.Components;

/// <summary>What todo writes in several places: an item's id as an element id, how an item comes back in words.</summary>
internal static class Bits
{
    /// <summary>A day beside others ("Do, 10. Dez"); one of another year says the year, else the order reads wrong.</summary>
    public static string Day(Base.Ui.FormatSpec format, DateOnly day, DateOnly today)
    {
        Span<char> b = stackalloc char[Base.Ui.Format.BufferSize];
        var words = new string(b[..Base.Ui.Format.Column(b, day, format)]);
        return day.Year == today.Year ? words : words + " " + day.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The id <c>item-&lt;id&gt;</c> of a row, so a redirect to <c>#item-&lt;id&gt;</c> keeps the place without script.</summary>
    public static void RowId(ref Html h, Guid id)
    {
        Span<char> buf = stackalloc char[41];
        "item-".AsSpan().CopyTo(buf);
        id.TryFormat(buf[5..], out var n);
        h.Set(Attr.Id, buf[..(5 + n)]);
    }

    /// <summary>How an item comes back, in words: "every 3 days", "7 days after the last time", "Every Mon, Thu", or "once".</summary>
    public static void Rule(ref Html h, Rule? rule, bool capital = false)
    {
        var words = RuleWords(h.Texts, rule);
        h.Text(capital ? char.ToUpperInvariant(words[0]) + words[1..] : words);
    }

    public static string RuleWords(TextSet texts, Rule? rule)
    {
        if (rule is null) return PlainText.Of(texts, "rule.once");
        if (rule.Kind == "weekdays")
        {
            var days = new List<string>(7);
            for (var d = 0; d < 7; d++) if ((rule.Days & (1 << d)) != 0) days.Add(PlainText.Of(texts, WeekdayKeys[d]));
            var said = (rule.N <= 1 ? PlainText.Of(texts, "rule.each") + " " : "") + string.Join(", ", days);
            return rule.N > 1 ? said + " · " + PlainText.Plural(texts, "rule.weeks", rule.N) : said;
        }
        if (rule.Kind == "every" && Recurrence.NthOf(rule) is var (nth, weekday))
            return PlainText.Of(texts, rule.N <= 1 ? "rule.month_nth" : "rule.months_nth", ("n", rule.N.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("nth", PlainText.Of(texts, "rule.nth." + nth)), ("day", PlainText.Of(texts, "fmt.weekday_long." + (weekday + 1))));
        if (rule is { Kind: "every", Unit: "month", N: 12 }) return PlainText.Of(texts, "rule.every.year");
        return PlainText.Plural(texts, Key(rule.Kind, rule.Unit), rule.N);
    }

    public static readonly string[] WeekdayKeys = ["fmt.weekday.1", "fmt.weekday.2", "fmt.weekday.3", "fmt.weekday.4", "fmt.weekday.5", "fmt.weekday.6", "fmt.weekday.7"];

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
    public static IComponent Beside(IComponent control, string id, string textKey) => new El(Tag.Div, new El(Tag.Div, control).Class("grow"), new InfoTip(id, textKey)).Class("line").Class("tip-row");

}
