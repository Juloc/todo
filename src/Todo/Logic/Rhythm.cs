using System.Globalization;
using Todo.Data;

namespace Todo.Logic;

/// <summary>A repeat as one short text ("once", "5-day", "2-week-1", "1-month-8", with "-after" counted from the last time) and as the fields of the rhythm's line. Pure.</summary>
public static class Rhythm
{
    public const string After = "-after";

    /// <summary>The fields of the line: "Alle <see cref="N"/> <see cref="Unit"/>" (day, week, month, year), the weekdays with weeks, the code of the n-th weekday with months (0: the day of the month), counted from the last time.</summary>
    public sealed record Line(bool Repeats, int N, string Unit, int Days, int Month, bool FromLast)
    {
        public static readonly Line Once = new(false, 1, "week", 0, 0, false);

        /// <summary>The short text of the line.</summary>
        public string Text()
        {
            if (!Repeats) return "once";
            var (n, unit) = Unit == "year" ? (N * 12, "month") : (N, Unit);
            var mask = unit == "week" ? Days & 127 : unit == "month" ? Month : 0;
            return n.ToString(CultureInfo.InvariantCulture) + "-" + unit + (mask > 0 ? "-" + mask.ToString(CultureInfo.InvariantCulture) : "") + (FromLast && mask == 0 ? After : "");
        }

        /// <summary>The rule the line stands for; null: none (or a number no rule takes).</summary>
        public Rule? Rule()
        {
            if (!Repeats) return null;
            var (n, unit) = Unit == "year" ? (N * 12, "month") : (N, Unit);
            if (n is < 1 or > 365) return null;
            if (unit == "week" && (Days & 127) != 0) return new Rule("weekdays", n, "week", Days & 127);
            if (unit == "month" && Month > 0) return new Rule("every", n, "month", Month);
            return new Rule(FromLast ? "after" : "every", n, unit, 0);
        }
    }

    public static Line Of(Rule? rule)
    {
        if (rule is null) return Line.Once;
        if (rule.Kind == "weekdays") return new(true, rule.N, "week", rule.Days, 0, false);
        var years = rule.Unit == "month" && rule.N % 12 == 0 && Recurrence.NthOf(rule) is null;
        return new(true, years ? rule.N / 12 : rule.N, years ? "year" : rule.Unit, 0, Recurrence.NthOf(rule) is null ? 0 : rule.Days, rule.Kind == "after");
    }

    /// <summary>
    /// What a written sentence says ("alle 5 Tage", "jeden zweiten Montag", "every 3 weeks", "am 1. jedes Monats"), read by the quick entry (<see cref="Capture"/>): the line and, when the words name a day, the first day. <c>Left</c> holds the
    /// words that are no part of it: then the sentence is not understood whole and nothing of it is taken. Null: no repeat in it at all.
    /// </summary>
    public static (Line Line, DateOnly? Start, string Left)? Read(string? said, DateOnly today)
    {
        if (Capture.ReadRepeat(said, today) is not var (r, start, left)) return null;
        var line = Of(new Rule(r.Comes == "weekdays" ? "weekdays" : "every", r.N, r.Unit, r.Comes == "weekdays" || r.Unit == "month" ? r.Days : 0));
        // "jeden zweiten Montag" is every two weeks from that Monday: the line shows the weekday too
        if (r.Comes != "weekdays" && r.Unit == "week" && start is { } on) line = line with { Days = 1 << Recurrence.DayBit(on) };
        return (line, start, left);
    }
}
