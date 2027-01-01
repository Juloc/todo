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

    /// <summary>The one wording of a rhythm, for every place that names one: "jeden zweiten Montag", "alle 3 Wochen am Montag und Donnerstag", "am ersten Montag im Monat", "alle 5 Tage, ab dem Erledigen". Lower case: a line that starts with it capitalises.</summary>
    public static string RuleWords(TextSet texts, Rule? rule)
    {
        if (rule is null) return PlainText.Of(texts, "rule.once");
        static string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string Day(int d) => PlainText.Of(texts, "fmt.weekday_long." + N(d + 1));
        if (rule.Kind == "weekdays")
        {
            var days = new List<string>(7);
            for (var d = 0; d < 7; d++) if ((rule.Days & (1 << d)) != 0) days.Add(Day(d));
            if (days.Count > 0)
            {
                if (rule is { N: <= 1, Days: 31 }) return PlainText.Of(texts, "rule.workdays");
                var said = days.Count == 1 ? days[0] : string.Join(", ", days.Take(days.Count - 1)) + " " + PlainText.Of(texts, "rule.and") + " " + days[^1];
                if (rule.N <= 1) return PlainText.Of(texts, "rule.each_day", ("day", said));
                if (rule.N == 2 && days.Count == 1) return PlainText.Of(texts, "rule.second_day", ("day", said));
                return PlainText.Of(texts, "rule.weeks_on", ("n", N(rule.N)), ("day", said));
            }
        }
        if (rule.Kind == "every" && Recurrence.NthOf(rule) is var (nth, weekday))
            return PlainText.Of(texts, rule.N <= 1 ? "rule.month_nth" : "rule.months_nth", ("n", N(rule.N)), ("nth", PlainText.Of(texts, "rule.nth." + N(nth))), ("day", Day(weekday)));
        var plain = rule is { Unit: "month" } && rule.N % 12 == 0
            ? PlainText.Plural(texts, "rule.years", rule.N / 12)
            : PlainText.Plural(texts, "rule.every." + (rule.Unit is "week" or "month" ? rule.Unit : "day"), rule.N);
        return rule.Kind == "after" ? PlainText.Of(texts, "rule.after", ("rhythm", plain)) : plain;
    }

    public static readonly string[] WeekdayKeys = ["fmt.weekday.1", "fmt.weekday.2", "fmt.weekday.3", "fmt.weekday.4", "fmt.weekday.5", "fmt.weekday.6", "fmt.weekday.7"];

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
