namespace Todo.Logic;

/// <summary>One time a title stood in the list: the day it was for, and whether it is still open.</summary>
public sealed record Occurrence(Guid Id, string Title, DateOnly Day, bool Open);

/// <summary>A title that comes back at a regular distance: every <see cref="N"/> <see cref="Unit"/> ("week" or "month"). <see cref="Title"/> and <see cref="Last"/> are the newest one's.</summary>
public sealed record RoutineFound(string Key, string Title, int N, string Unit, DateOnly Last);

/// <summary>Finds what should be a routine instead of many tasks (the Google import). Pure: no clock, no database.</summary>
public static class Routines
{
    /// <summary>This many different days make a rhythm: two distances that agree.</summary>
    public const int Times = 3;

    /// <summary>The same title: trimmed, one space between words, letters' case aside. Titles that only look alike are different ones.</summary>
    public static string Key(string title) => string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>Every title with a regular rhythm, the newest first.</summary>
    public static RoutineFound[] Find(IEnumerable<Occurrence> all)
    {
        var found = new List<RoutineFound>();
        foreach (var group in all.GroupBy(o => Key(o.Title)))
        {
            var days = group.Select(o => o.Day).Distinct().Order().ToArray();
            if (group.Key.Length == 0 || days.Length < Times) continue;
            var gaps = days.Skip(1).Select((day, i) => day.DayNumber - days[i].DayNumber).ToArray();
            var (n, unit) = gaps.All(g => g is >= 6 and <= 8) ? (1, "week")
                : gaps.All(g => g is >= 13 and <= 15) ? (2, "week")
                : gaps.All(g => g is >= 27 and <= 32) ? (1, "month")
                : (0, "");
            if (n == 0) continue;
            var newest = group.OrderByDescending(o => o.Day).First();
            found.Add(new(group.Key, newest.Title.Trim(), n, unit, newest.Day));
        }
        return [.. found.OrderByDescending(f => f.Last).ThenBy(f => f.Key, StringComparer.Ordinal)];
    }

    /// <summary>The first day of the rhythm from <paramref name="last"/> that is not before <paramref name="today"/> (the last day itself when it still lies ahead).</summary>
    public static DateOnly Start(DateOnly last, int n, string unit, DateOnly today)
    {
        var day = last;
        for (var k = 1; day < today; k++) day = Recurrence.Add(last, n * k, unit);
        return day;
    }
}
