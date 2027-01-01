using Todo.Data;

namespace Todo.Logic;

/// <summary>When a chore is due next. Pure: no clock, no database, so every case is a table test.</summary>
public static class Recurrence
{
    /// <summary>
    /// The next due day. <paramref name="lastDoneOn"/> is the newest day it was done, <paramref name="lastDueOn"/> the newest due day a completion settled
    /// (an early tick settles the day it was due for). Never done: <paramref name="startsOn"/>.
    /// </summary>
    public static DateOnly Next(Rule rule, DateOnly startsOn, DateOnly? lastDoneOn, DateOnly? lastDueOn)
    {
        // never before the first day: a start moved into the future postpones the chore, also when its history is older
        var next = NextOf(rule, startsOn, lastDoneOn, lastDueOn);
        return next < startsOn ? startsOn : next;
    }

    private static DateOnly NextOf(Rule rule, DateOnly startsOn, DateOnly? lastDoneOn, DateOnly? lastDueOn)
    {
        if (lastDoneOn is null && lastDueOn is null) return rule.Kind == "weekdays" ? FirstWeekday(rule, startsOn, startsOn.AddDays(-1)) : startsOn;
        switch (rule.Kind)
        {
            case "after":
                // n units after it was last done; counted from the completion, early or late
                return Add(lastDoneOn ?? lastDueOn!.Value, rule.N, rule.Unit);
            case "every":
                // the first day of the rhythm after the newest day done or settled: a late tick keeps the rhythm, an early one settles the coming day
                return FirstOfRhythmAfter(rule, startsOn, Max(lastDoneOn, lastDueOn));
            default:
                return FirstWeekday(rule, startsOn, Max(lastDoneOn, lastDueOn));
        }
    }

    public static DateOnly Add(DateOnly day, int n, string unit) => unit switch
    {
        "week" => day.AddDays(7 * n),
        "month" => day.AddMonths(n),            // clamps to the month's last day (31 Jan + 1 = 28/29 Feb)
        _ => day.AddDays(n),
    };

    private static DateOnly Max(DateOnly? a, DateOnly? b) => a is null ? b!.Value : b is null ? a.Value : (a.Value > b.Value ? a.Value : b.Value);

    /// <summary>The first day of the rhythm starts_on + k·n·unit (k ≥ 0) that is after <paramref name="after"/>; months always from the anchor, never from the previous day.</summary>
    private static DateOnly FirstOfRhythmAfter(Rule rule, DateOnly startsOn, DateOnly after)
    {
        if (startsOn > after) return startsOn;
        if (rule.Unit == "month" && NthOf(rule) is var (nth, weekday))
        {
            var from = (after.Year - startsOn.Year) * 12 + after.Month - startsOn.Month;
            for (var k = Math.Max(0, from / rule.N - 1); ; k++)
            {
                var d = NthWeekday(startsOn.AddMonths(k * rule.N), nth, weekday);
                if (d > after && d >= startsOn) return d;
            }
        }
        if (rule.Unit == "month")
        {
            // from the anchor each time, so the day of starts_on comes back after a short month (31 Jan, 28 Feb, 31 Mar)
            var months = (after.Year - startsOn.Year) * 12 + after.Month - startsOn.Month;
            var k = Math.Max(0, months / rule.N - 1);
            while (true)
            {
                var d = startsOn.AddMonths(k * rule.N);
                if (d > after) return d;
                k++;
            }
        }
        var step = rule.Unit == "week" ? 7 * rule.N : rule.N;
        var gone = after.DayNumber - startsOn.DayNumber;
        return startsOn.AddDays((gone / step + 1) * step);
    }

    /// <summary>Weeks start on Monday (the bits: Monday = 1 … Sunday = 64). The first chosen weekday after <paramref name="after"/>, not before starts_on, in a week that is a multiple of n weeks from the week of starts_on.</summary>
    private static DateOnly FirstWeekday(Rule rule, DateOnly startsOn, DateOnly after)
    {
        var days = rule.Days & 127;
        if (days == 0) days = 1 << DayBit(startsOn);           // no day chosen: the weekday of starts_on
        var from = after.AddDays(1);
        if (from < startsOn) from = startsOn;
        var anchorWeek = WeekStart(startsOn);
        var n = Math.Max(1, rule.N);
        for (var i = 0; i < 7 * n + 7; i++)
        {
            var d = from.AddDays(i);
            var weeks = (WeekStart(d).DayNumber - anchorWeek.DayNumber) / 7;
            if (weeks % n == 0 && (days & (1 << DayBit(d))) != 0) return d;
        }
        return from;   // not reached: one of the chosen days lies in every n-th week
    }

    /// <summary>"On the n-th weekday of the month" as <see cref="Rule.Days"/> of an "every … month" rule: n (1 to 4, 5 = the last) times 8 plus the weekday (Monday = 0). 0 in such a rule: the day of the month of starts_on.</summary>
    public static int NthCode(int nth, int weekday) => Math.Clamp(nth, 1, 5) * 8 + weekday;

    /// <summary>The code of the weekday a day is in its month: the 29th to 31st are the last one.</summary>
    public static int NthCode(DateOnly day) => NthCode((day.Day - 1) / 7 + 1, DayBit(day));

    public static (int Nth, int Weekday)? NthOf(Rule rule) => rule is { Unit: "month", Days: >= 8 } && rule.Days / 8 <= 5 && rule.Days % 8 < 7 ? (rule.Days / 8, rule.Days % 8) : null;

    /// <summary>That weekday in the month of <paramref name="month"/>.</summary>
    public static DateOnly NthWeekday(DateOnly month, int nth, int weekday)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        var d = first.AddDays((weekday - DayBit(first) + 7) % 7 + 7 * (nth - 1));
        return d.Month == month.Month ? d : d.AddDays(-7);
    }

    /// <summary>Monday = 0 … Sunday = 6.</summary>
    public static int DayBit(DateOnly d) => ((int)d.DayOfWeek + 6) % 7;

    private static DateOnly WeekStart(DateOnly d) => d.AddDays(-DayBit(d));

    /// <summary>overdue, due (today), soon (within 7 days), later; paused stands above all.</summary>
    public static string StateOf(DateOnly due, DateOnly today, bool paused) =>
        paused ? "paused" : due < today ? "overdue" : due == today ? "due" : due.DayNumber - today.DayNumber <= 7 ? "soon" : "later";
}
