namespace Todo.Chores;

/// <summary>The numbers of a chore, only from its history (scope rule 2). Pure: the days in, the numbers out.</summary>
public static class ChoreStats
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

    /// <summary>Completions per month for the last 12 months, the oldest first: (first day of the month, count).</summary>
    public static List<(DateOnly Month, int Count)> PerMonth(IEnumerable<DateOnly> doneOn, DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(-11);
        var list = Enumerable.Range(0, 12).Select(i => (Month: first.AddMonths(i), Count: 0)).ToList();
        foreach (var d in doneOn)
        {
            if (d < first || d > today) continue;
            var i = (d.Year - first.Year) * 12 + d.Month - first.Month;
            list[i] = (list[i].Month, list[i].Count + 1);
        }
        return list;
    }
}
