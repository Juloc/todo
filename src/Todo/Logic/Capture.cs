using System.Globalization;

namespace Todo.Logic;

/// <summary>An area a capture line may name: <see cref="Household"/> says whether it is the household's (a household item sits only in a household area).</summary>
public sealed record CaptureArea(Guid Id, string Name, bool Household);

/// <summary>A label a capture line may name (one the person may use: the household's and their own).</summary>
public sealed record CaptureLabel(Guid Id, string Name);

/// <summary>A person a capture line may name.</summary>
public sealed record CapturePerson(Guid Id, string Name);

/// <summary>How a captured line says an item comes back, in the terms of <see cref="Todo.Data.Rule"/> (<c>every</c> or <c>weekdays</c>; <see cref="Days"/> are the weekday bits, Monday = 1).</summary>
public sealed record CaptureRepeat(string Comes, int N, string Unit, int Days);

/// <summary>What one line of quick capture says: the title that is left, and the marks that were found (null: not named). <see cref="LabelIds"/> are the labels named, in the order they stand (null: none); <see cref="Priority"/> is 1 (high), 2 (normal) or 3 (low).</summary>
public sealed record Captured(string Title, Guid? AreaId, Guid? PersonId, DateOnly? Day, TimeOnly? Time = null, CaptureRepeat? Repeat = null, Guid[]? LabelIds = null, int? Priority = null);

/// <summary>
/// Quick capture (docs/DECISIONS.md, 2026-12-04), pure: one line becomes a title and the marks it names, and nothing else is guessed. <c>#area</c> is an area the person may use, by name,
/// <c>@label</c> a label the person may use (several are allowed), <c>+person</c> a person of the household by name (a name of several words is matched as a whole, the longest first, for areas and labels too),
/// <c>!1</c>, <c>!2</c>, <c>!3</c> the priority (1 high, 2 normal, 3 low; the first counts). The old <c>@person</c> still names a person, but only where no label of that name exists. A day word is <c>today</c>, <c>tomorrow</c>, <c>heute</c>,
/// <c>morgen</c>, a weekday name in German or English (the next such day, never today), <c>d.m.</c> (the next such day, today included) or <c>yyyy-mm-dd</c>. The first of each kind counts; a
/// mark that matches nothing (<c>#x</c>, <c>@x</c>, <c>31.2.</c>) stays in the title. A person named by <c>+</c> (or the old <c>@</c>) makes the item the household's, so then only a household area counts.
/// A time of day is <c>18:00</c>, <c>18 Uhr</c>, <c>18:30 Uhr</c>, <c>um 18:30</c>, <c>6pm</c>, <c>6am</c>, <c>6:30 pm</c> (a separate "am" is not a time: it is the German word), <c>at 6pm</c>; a repeat is <c>täglich</c>/<c>daily</c>, <c>wöchentlich</c>/<c>weekly</c>, <c>monatlich</c>/<c>monthly</c>,
/// <c>jeden Tag</c>/<c>every day</c> (and week, month), <c>alle 3 Tage</c>/<c>every 3 days</c> (weeks, months), and <c>jeden Mo und Do</c>/<c>every monday and thursday</c> (weekday names of that language, full or short, joined by und/and/comma; "every so often" is no repeat).
/// A time without a day and without a repeat means today (a time needs a day to mean anything). Nothing is dropped from the title but what was understood (a German "am" right before the day word that was taken goes with it: "am Montag").
/// </summary>
public static class Capture
{
    private static readonly string[][] Weekdays =
    [
        ["monday", "montag"], ["tuesday", "dienstag"], ["wednesday", "mittwoch"], ["thursday", "donnerstag"], ["friday", "freitag"], ["saturday", "samstag"], ["sunday", "sonntag"],
    ];

    public static Captured Parse(string? text, DateOnly today, IReadOnlyList<CaptureArea> areas, IReadOnlyList<CapturePerson> people, IReadOnlyList<CaptureLabel>? labels = null)
    {
        var words = (text ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var used = new bool[words.Length];
        Guid? person = null;
        Guid? area = null;
        DateOnly? day = null;
        TimeOnly? time = null;
        CaptureRepeat? repeat = null;
        int? priority = null;
        List<Guid>? labelIds = null;
        for (var i = 0; i < words.Length && person is null; i++)
            if (words[i].Length > 1 && words[i][0] == '+' && Match(words, i, '+', people, p => p.Name) is { } hit)
            {
                person = hit.Item.Id;
                for (var k = 0; k < hit.Words; k++) used[i + k] = true;
            }
        // @ is a label; where no label of that name exists it is the old way to name a person (the first person counts)
        for (var i = 0; i < words.Length; i++)
        {
            if (used[i] || words[i].Length < 2 || words[i][0] != '@') continue;
            if (labels is { Count: > 0 } && Match(words, i, '@', labels, l => l.Name) is { } found)
            {
                (labelIds ??= []).Remove(found.Item.Id);
                labelIds.Add(found.Item.Id);
                for (var k = 0; k < found.Words; k++) used[i + k] = true;
            }
            else if (person is null && Match(words, i, '@', people, p => p.Name) is { } hit)
            {
                person = hit.Item.Id;
                for (var k = 0; k < hit.Words; k++) used[i + k] = true;
            }
        }
        for (var i = 0; i < words.Length && priority is null; i++)
            if (!used[i] && words[i].Length == 2 && words[i][0] == '!' && words[i][1] is >= '1' and <= '3') { priority = words[i][1] - '0'; used[i] = true; }
        for (var i = 0; i < words.Length && area is null; i++)
            if (words[i].Length > 1 && words[i][0] == '#' && Match(words, i, '#', areas.Where(a => person is null || a.Household).ToList(), a => a.Name) is { } hit)
            {
                area = hit.Item.Id;
                for (var k = 0; k < hit.Words; k++) used[i + k] = true;
            }
        // a repeat first (its weekday names are not a day), then the time, then the day word
        for (var i = 0; i < words.Length && repeat is null; i++)
            if (!used[i] && Repeat(words, i, used) is { } r) { repeat = r.Repeat; for (var k = 0; k < r.Words; k++) used[i + k] = true; }
        for (var i = 0; i < words.Length && time is null; i++)
            if (!used[i] && TimeAt(words, i, used) is { } t) { time = t.Time; for (var k = 0; k < t.Words; k++) used[i + k] = true; }
        for (var i = 0; i < words.Length && day is null; i++)
            if (!used[i] && Day(words[i], today) is { } d) { day = d; used[i] = true; if (i > 0 && !used[i - 1] && words[i - 1].Equals("am", StringComparison.OrdinalIgnoreCase)) used[i - 1] = true; }      // the German "am" right before the day goes with it (am Montag); elsewhere it stays
        if (time is not null && day is null && repeat is null) day = today;
        var title = string.Join(' ', words.Where((_, i) => !used[i]));
        return new Captured(title, area, person, day, time, repeat, labelIds?.ToArray(), priority);
    }

    // the names of a repeat's weekdays by language: German after "jeden" (short "so", "do", "mi" ... included), English after "every" (so "every so often" is no Sunday rule)
    private static readonly string[][] WeekdayNamesDe =
    [
        ["montag", "mo"], ["dienstag", "di"], ["mittwoch", "mi"], ["donnerstag", "do"], ["freitag", "fr"], ["samstag", "sa"], ["sonntag", "so"],
    ];

    private static readonly string[][] WeekdayNamesEn =
    [
        ["monday", "mon"], ["tuesday", "tue", "tues"], ["wednesday", "wed"], ["thursday", "thu", "thur", "thurs"], ["friday", "fri"], ["saturday", "sat"], ["sunday", "sun"],
    ];

    private static int WeekdayOf(string word, bool german)
    {
        var w = word.TrimEnd(',').ToLowerInvariant();
        var names = german ? WeekdayNamesDe : WeekdayNamesEn;
        for (var d = 0; d < 7; d++) if (Array.IndexOf(names[d], w) >= 0) return d;
        return -1;
    }

    /// <summary>The repeat the words from <paramref name="at"/> on say, with how many words it takes; null when they say none.</summary>
    private static (CaptureRepeat Repeat, int Words)? Repeat(string[] words, int at, bool[] used)
    {
        bool Free(int k) => at + k < words.Length && !used[at + k];
        var w0 = words[at].ToLowerInvariant();
        switch (w0)
        {
            case "täglich" or "taeglich" or "daily" or "everyday": return (new CaptureRepeat("every", 1, "day", 0), 1);
            case "wöchentlich" or "woechentlich" or "weekly": return (new CaptureRepeat("every", 1, "week", 0), 1);
            case "monatlich" or "monthly": return (new CaptureRepeat("every", 1, "month", 0), 1);
        }
        if (w0 is not ("jeden" or "jede" or "alle" or "every") || !Free(1)) return null;
        var w1 = words[at + 1].ToLowerInvariant();
        if (w0 is "jeden" or "jede" or "every")
        {
            if (w1 is "tag" or "day") return (new CaptureRepeat("every", 1, "day", 0), 2);
            if (w1 is "woche" or "week") return (new CaptureRepeat("every", 1, "week", 0), 2);
            if (w1 is "monat" or "month") return (new CaptureRepeat("every", 1, "month", 0), 2);
        }
        if (w0 is "alle" or "every" && Free(2) && w1.Length <= 3 && int.TryParse(w1, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 365)
        {
            var unit = words[at + 2].ToLowerInvariant() switch
            {
                "tage" or "tagen" or "tag" or "days" or "day" => "day",
                "wochen" or "woche" or "weeks" or "week" => "week",
                "monate" or "monaten" or "monat" or "months" or "month" => "month",
                _ => null,
            };
            if (unit is not null) return (new CaptureRepeat("every", n, unit, 0), 3);
        }
        if (w0 is "jeden" or "every")
        {
            // weekday names joined by "und", "and", "&" or a comma: "every mon and thu", "jeden Mo, Do und Sa"
            var bits = 0;
            var k = 1;
            var german = w0 is "jeden";
            while (Free(k) && WeekdayOf(words[at + k], german) is var d and >= 0)
            {
                bits |= 1 << d;
                var last = k;
                k++;
                if (Free(k) && words[at + k].ToLowerInvariant() is "und" or "and" or "&" && Free(k + 1) && WeekdayOf(words[at + k + 1], german) >= 0) k++;
                else if (!words[at + last].EndsWith(',')) break;
            }
            if (bits != 0) return (new CaptureRepeat("weekdays", 1, "week", bits), k);
        }
        return null;
    }

    /// <summary>The time of day the words from <paramref name="at"/> on say (with an "um" or "at" before it), and how many words; null when they say none.</summary>
    private static (TimeOnly Time, int Words)? TimeAt(string[] words, int at, bool[] used)
    {
        if (words[at].ToLowerInvariant() is "um" or "at" && at + 1 < words.Length && !used[at + 1] && TimeCore(words, at + 1, used) is { } after) return (after.Time, after.Words + 1);
        return TimeCore(words, at, used);
    }

    private static (TimeOnly Time, int Words)? TimeCore(string[] words, int at, bool[] used)
    {
        var w = words[at].ToLowerInvariant().TrimEnd(',');
        var cut = 0;
        while (cut < w.Length && (char.IsAsciiDigit(w[cut]) || w[cut] == ':')) cut++;
        if (cut == 0) return null;
        var number = w[..cut];
        var suffix = w[cut..];
        var words1 = 1;
        // a separate "am" is never the suffix: in German it is the preposition ("um 3 am Bahnhof"); "3am", "6 pm" and "6 Uhr" stay times
        if (suffix.Length == 0 && at + 1 < words.Length && !used[at + 1] && words[at + 1].ToLowerInvariant().TrimEnd(',') is "uhr" or "pm") { suffix = words[at + 1].ToLowerInvariant().TrimEnd(','); words1 = 2; }
        if (suffix is not ("" or "uhr" or "am" or "pm")) return null;
        int hour, minute = 0;
        var parts = number.Split(':');
        if (parts.Length == 1)
        {
            if (suffix.Length == 0 || parts[0].Length is 0 or > 2) return null;       // "18" alone is a number, not a time
            hour = int.Parse(parts[0], CultureInfo.InvariantCulture);
        }
        else
        {
            if (parts.Length != 2 || parts[0].Length is 0 or > 2 || parts[1].Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hour)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minute)) return null;
        }
        if (minute > 59) return null;
        if (suffix is "am" or "pm")
        {
            if (hour is < 1 or > 12) return null;
            hour = hour % 12 + (suffix == "pm" ? 12 : 0);
        }
        else if (hour > 23) return null;
        return (new TimeOnly(hour, minute), words1);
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
