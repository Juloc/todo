namespace Todo.Logic;

/// <summary>Whether the tasks of one title in one list are a repeat of Google's own: only what stands at a steady distance, never two open at once or different times of day. Pure.</summary>
public static class Series
{
    public sealed record Occurrence(DateOnly Due, TimeOnly? Time, bool Done);

    /// <summary>Every <see cref="N"/> <see cref="Unit"/> (day, week, month); <see cref="Next"/> is the day of the open one, else the day the next is expected.</summary>
    /// <summary><see cref="Left"/>: the place in the list of the one that is no part of it, or -1.</summary>
    public sealed record Found(int N, string Unit, DateOnly Next, int Left = -1);

    /// <summary>Titles compare without case and with single spaces.</summary>
    public static string Key(string title) => string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>At least three done, or two done and one open, at one steady distance (the same days, or the same day of the month); null: no series.</summary>
    public static Found? Of(IReadOnlyList<Occurrence> seen)
    {
        // two open at once are two things
        if (seen.Count(o => !o.Done) > 1) return null;
        if (Steady(seen) is { } all) return all;
        // one task of the same title far from the days of the others is a thing of its own
        for (var i = 0; i < seen.Count; i++)
        {
            if (Steady([.. seen.Where((_, k) => k != i)]) is not { } rest) continue;
            var others = seen.Where((_, k) => k != i).Select(o => o.Due).Append(rest.Next);
            if (others.Min(d => Math.Abs(d.DayNumber - seen[i].Due.DayNumber)) > Half(rest.N, rest.Unit)) return rest with { Left = i };
        }
        return null;
    }

    /// <summary>Half of the distance of a series, in days: what lies further from the expected day is no part of it.</summary>
    public static int Half(int n, string unit) => (unit == "month" ? 30 * n : unit == "week" ? 7 * n : n) / 2;

    private static Found? Steady(IReadOnlyList<Occurrence> seen)
    {
        var open = seen.Count(o => !o.Done);
        if (open > 1 || seen.Count - open < (open == 1 ? 2 : 3)) return null;
        if (seen.Select(o => o.Time).Distinct().Count() > 1) return null;
        var days = seen.OrderBy(o => o.Due).Select(o => o.Due).ToArray();
        // the open one is the newest
        if (open == 1 && seen.First(o => !o.Done).Due != days[^1]) return null;
        var gaps = days.Zip(days.Skip(1), (a, b) => b.DayNumber - a.DayNumber).ToArray();
        int n;
        string unit;
        var months = days.Zip(days.Skip(1), (a, b) => (b.Year - a.Year) * 12 + b.Month - a.Month).ToArray();
        if (months.Distinct().Count() == 1 && months[0] > 0 && days.All(d => d.Day == days[0].Day)) (n, unit) = (months[0], "month");
        else if (gaps.Distinct().Count() == 1 && gaps[0] is > 0 and <= 365) (n, unit) = gaps[0] % 7 == 0 ? (gaps[0] / 7, "week") : (gaps[0], "day");
        else return null;
        return new Found(n, unit, open == 1 ? days[^1] : Recurrence.Add(days[^1], n, unit));
    }
}
