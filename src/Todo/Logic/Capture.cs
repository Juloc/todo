using System.Globalization;

namespace Todo.Logic;

/// <summary>An area a capture line may name: <see cref="Household"/> says whether it is the household's (a household item sits only in a household area).</summary>
public sealed record CaptureArea(Guid Id, string Name, bool Household);

/// <summary>A person a capture line may name.</summary>
public sealed record CapturePerson(Guid Id, string Name);

/// <summary>What one line of quick capture says: the title that is left, and the marks that were found (null: not named).</summary>
public sealed record Captured(string Title, Guid? AreaId, Guid? PersonId, DateOnly? Day);

/// <summary>
/// Quick capture (docs/DECISIONS.md, 2026-12-04), pure: one line becomes a title and up to three marks, and nothing else is guessed. <c>#area</c> is an area the person may use, by name,
/// <c>@person</c> a person of the household by name (a name of several words is matched as a whole, the longest first), and a day word is <c>today</c>, <c>tomorrow</c>, <c>heute</c>,
/// <c>morgen</c>, a weekday name in German or English (the next such day, never today), <c>d.m.</c> (the next such day, today included) or <c>yyyy-mm-dd</c>. The first of each kind counts; a
/// mark that matches nothing (<c>#x</c>, <c>@x</c>, <c>31.2.</c>) stays in the title. A person named by <c>@</c> makes the item the household's, so then only a household area counts.
/// </summary>
public static class Capture
{
    private static readonly string[][] Weekdays =
    [
        ["monday", "montag"], ["tuesday", "dienstag"], ["wednesday", "mittwoch"], ["thursday", "donnerstag"], ["friday", "freitag"], ["saturday", "samstag"], ["sunday", "sonntag"],
    ];

    public static Captured Parse(string? text, DateOnly today, IReadOnlyList<CaptureArea> areas, IReadOnlyList<CapturePerson> people)
    {
        var words = (text ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var used = new bool[words.Length];
        Guid? person = null;
        Guid? area = null;
        DateOnly? day = null;
        for (var i = 0; i < words.Length && person is null; i++)
            if (words[i].Length > 1 && words[i][0] == '@' && Match(words, i, '@', people, p => p.Name) is { } hit)
            {
                person = hit.Item.Id;
                for (var k = 0; k < hit.Words; k++) used[i + k] = true;
            }
        for (var i = 0; i < words.Length && area is null; i++)
            if (words[i].Length > 1 && words[i][0] == '#' && Match(words, i, '#', areas.Where(a => person is null || a.Household).ToList(), a => a.Name) is { } hit)
            {
                area = hit.Item.Id;
                for (var k = 0; k < hit.Words; k++) used[i + k] = true;
            }
        for (var i = 0; i < words.Length && day is null; i++)
            if (!used[i] && Day(words[i], today) is { } d) { day = d; used[i] = true; }
        var title = string.Join(' ', words.Where((_, i) => !used[i]));
        return new Captured(title, area, person, day);
    }

    /// <summary>The candidate whose name (with its mark) is the words from <paramref name="at"/> on, the longest name first; null when none is.</summary>
    private static (T Item, int Words)? Match<T>(string[] words, int at, char mark, IReadOnlyList<T> candidates, Func<T, string> name)
    {
        (T Item, int Words)? best = null;
        foreach (var c in candidates)
        {
            var parts = name(c).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || at + parts.Length > words.Length || (best is { } b && b.Words >= parts.Length)) continue;
            var same = string.Equals(words[at], mark + parts[0], StringComparison.OrdinalIgnoreCase);
            for (var k = 1; same && k < parts.Length; k++) same = string.Equals(words[at + k], parts[k], StringComparison.OrdinalIgnoreCase);
            if (same) best = (c, parts.Length);
        }
        return best;
    }

    /// <summary>The day a word names, or null.</summary>
    public static DateOnly? Day(string word, DateOnly today)
    {
        var w = word.ToLowerInvariant();
        if (w is "today" or "heute") return today;
        if (w is "tomorrow" or "morgen") return today.AddDays(1);
        for (var d = 0; d < 7; d++)
            if (w == Weekdays[d][0] || w == Weekdays[d][1])
            {
                var ahead = (d - Recurrence.DayBit(today) + 7) % 7;          // DayBit: Monday 0 … Sunday 6
                return today.AddDays(ahead == 0 ? 7 : ahead);
            }
        if (w.Length == 10 && w[4] == '-' && w[7] == '-' && DateOnly.TryParseExact(w, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso)) return iso;
        if (w.Length is >= 4 and <= 6 && w[^1] == '.')
        {
            var parts = w[..^1].Split('.');
            if (parts.Length == 2 && parts[0].Length <= 2 && parts[1].Length <= 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var dd)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var mm) && mm is >= 1 and <= 12 && dd >= 1 && dd <= DateTime.DaysInMonth(2000, mm))
            {
                foreach (var year in new[] { today.Year, today.Year + 1, today.Year + 2, today.Year + 3, today.Year + 4 })
                    if (dd <= DateTime.DaysInMonth(year, mm) && new DateOnly(year, mm, dd) is var date && date >= today) return date;
            }
        }
        return null;
    }
}
