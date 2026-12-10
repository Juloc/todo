using Base.Ui;
using Todo.Data;

namespace Todo.Logic;

/// <summary>The numbers of an item, only from its history (scope rule 2). Pure: the days in, the numbers out. Carried over from ChoreStats of 0.2.1 with its tests.</summary>
public static class ItemStats
{
    /// <summary>How many completions fall into the last <paramref name="days"/> days, today included (two on one day count as two).</summary>
    public static int CountIn(IEnumerable<DateOnly> doneOn, DateOnly today, int days) =>
        doneOn.Count(d => d <= today && d.DayNumber > today.DayNumber - days);

    public const int GapCount = 10, GapYears = 3;

    /// <summary>
    /// The usual gap in days: the median of the last <see cref="GapCount"/> gaps between distinct days, none older than <see cref="GapYears"/> years
    /// (so it works for a yearly chore and shows the present habit of a daily one). Null below three distinct days (two gaps).
    /// The median, so one forgotten month does not distort it; of an even count the mean of the middle two (the page rounds to whole days).
    /// </summary>
    public static double? UsualGap(IEnumerable<DateOnly> doneOn, DateOnly today)
    {
        var days = doneOn.Where(d => d <= today && d.DayNumber > today.DayNumber - 365 * GapYears).Distinct().OrderDescending().Take(GapCount + 1).Order().ToList();
        if (days.Count < 3) return null;
        var gaps = new List<int>(days.Count - 1);
        for (var i = 1; i < days.Count; i++) gaps.Add(days[i].DayNumber - days[i - 1].DayNumber);
        gaps.Sort();
        var m = gaps.Count / 2;
        return gaps.Count % 2 == 1 ? gaps[m] : (gaps[m - 1] + gaps[m]) / 2.0;
    }

    public const int Weeks = 52, Tones = 3;

    /// <summary>The Monday of the week of <paramref name="day"/> (weeks start on Monday, as the rule's bits do).</summary>
    public static DateOnly Monday(DateOnly day) => day.AddDays(-Recurrence.DayBit(day));

    /// <summary>
    /// The last 52 weeks as squares, the oldest first and this week last, and the legend: the people who did it, most often first. The first <see cref="Tones"/> people get a tone
    /// each; everybody after them shares the last tone, so the squares never need more colours than the tokens have. A week's tone is the person who did it most that week
    /// (on a tie, the one with more times in the year). An account that is gone (null) is a person of its own.
    /// </summary>
    public static (WeekSquare[] Weeks, LegendEntry[] Legend) Year(IReadOnlyList<(DateOnly DoneOn, Guid? By, string? Name)> done, DateOnly today)
    {
        var first = Monday(today).AddDays(-7 * (Weeks - 1));
        var inYear = done.Where(d => d.DoneOn >= first && d.DoneOn <= today).ToList();
        var people = inYear.GroupBy(d => d.By).Select(g => (By: g.Key, Name: g.First().Name, Times: g.Count())).OrderByDescending(p => p.Times).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();
        var tone = new Dictionary<Guid, int>();
        var goneTone = 0;
        for (var i = 0; i < people.Count; i++)
        {
            var t = Math.Min(i + 1, Tones);
            if (people[i].By is { } id) tone[id] = t; else goneTone = t;
        }
        int ToneOf(Guid? by) => by is { } id ? tone[id] : goneTone;
        int YearTimes(Guid? by) { foreach (var p in people) if (p.By == by) return p.Times; return 0; }

        var weeks = new WeekSquare[Weeks];
        for (var w = 0; w < Weeks; w++)
        {
            var monday = first.AddDays(7 * w);
            var ofWeek = inYear.Where(d => d.DoneOn >= monday && d.DoneOn < monday.AddDays(7)).ToList();
            if (ofWeek.Count == 0) { weeks[w] = new WeekSquare(monday, 0, 0); continue; }
            var top = ofWeek.GroupBy(d => d.By).OrderByDescending(g => g.Count()).ThenByDescending(g => YearTimes(g.Key)).First().Key;
            weeks[w] = new WeekSquare(monday, ToneOf(top), ofWeek.Count);
        }
        var legend = new List<LegendEntry>();
        var others = 0;
        for (var i = 0; i < people.Count; i++)
        {
            if (i < Tones - 1 || people.Count == Tones) legend.Add(new LegendEntry(i + 1, people[i].Name, people[i].Times));
            else others += people[i].Times;
        }
        if (others > 0) legend.Add(new LegendEntry(Tones, null, others, Others: true));
        return (weeks, legend.ToArray());
    }

    /// <summary>
    /// Who did the item how often: per person the completions of the last 30 days and of the last 52 weeks (the squares' year), most in the year first, then by name. An account that is gone
    /// (null) is one entry of its own. Pure: the completions in, the numbers out.
    /// </summary>
    public static PersonCount[] PerPerson(IReadOnlyList<(DateOnly DoneOn, Guid? By, string? Name)> done, DateOnly today)
    {
        var first = Monday(today).AddDays(-7 * (Weeks - 1));
        var counts = new Dictionary<Guid, (string? Name, int Last30, int Year)>();     // Guid.Empty: an account that is gone
        foreach (var d in done)
        {
            if (d.DoneOn < first || d.DoneOn > today) continue;
            var key = d.By ?? Guid.Empty;
            counts.TryGetValue(key, out var c);
            counts[key] = (c.Name ?? d.Name, c.Last30 + (d.DoneOn.DayNumber > today.DayNumber - 30 ? 1 : 0), c.Year + 1);
        }
        var list = new List<PersonCount>(counts.Count);
        foreach (var (by, c) in counts) list.Add(new PersonCount(by == Guid.Empty ? null : by, c.Name, c.Last30, c.Year));
        list.Sort((a, b) => a.Year != b.Year ? b.Year.CompareTo(a.Year) : string.CompareOrdinal(a.Name, b.Name));
        return list.ToArray();
    }

    /// <summary>
    /// The last twelve months as squares, the oldest first and this month last: how often it was done in each and who did it most (on a tie the first by name). Pure.
    /// </summary>
    public static MonthSquare[] Months(IReadOnlyList<(DateOnly DoneOn, Guid? By, string? Name)> done, DateOnly today)
    {
        var months = new MonthSquare[12];
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        for (var k = 0; k < 12; k++)
        {
            var month = thisMonth.AddMonths(k - 11);
            var next = month.AddMonths(1);
            var of = done.Where(d => d.DoneOn >= month && d.DoneOn < next).ToList();
            if (of.Count == 0) { months[k] = new MonthSquare(month, 0, null); continue; }
            var top = of.GroupBy(d => d.By).OrderByDescending(g => g.Count()).ThenBy(g => g.First().Name, StringComparer.Ordinal).First();
            months[k] = new MonthSquare(month, of.Count, top.First().Name);
        }
        return months;
    }
}
