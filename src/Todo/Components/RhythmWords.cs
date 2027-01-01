using System.Globalization;
using Base.Ui;
using Todo.Logic;
using Todo.Data;

namespace Todo.Components;

/// <summary>The words of the months' choices of a repeat.</summary>
internal static class RhythmWords
{
    public static string MonthDay(TextSet texts, DateOnly day) => PlainText.Of(texts, "win.month_day", ("d", day.Day.ToString(CultureInfo.InvariantCulture)));

    public static string Nth(TextSet texts, int code) =>
        Recurrence.NthOf(new Rule("every", 1, "month", code)) is var (nth, weekday)
            ? PlainText.Of(texts, "win.month_nth", ("nth", PlainText.Of(texts, "rule.nth." + nth.ToString(CultureInfo.InvariantCulture))), ("day", PlainText.Of(texts, "fmt.weekday_long." + (weekday + 1).ToString(CultureInfo.InvariantCulture))))
            : "";

    public static string Capital(string words) => words.Length == 0 ? words : char.ToUpper(words[0], CultureInfo.CurrentCulture) + words[1..];
}
