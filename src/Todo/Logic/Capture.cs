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

/// <summary>What one line of quick capture says: the title that is left, and the marks that were found (null: not named). <see cref="LabelIds"/> are the labels named, in the order they stand (null: none); <see cref="Priority"/> is 1 (high), 2 (normal) or 3 (low); <see cref="Minutes"/> is the size (1 to 600).</summary>
public sealed record Captured(string Title, Guid? AreaId, Guid? PersonId, DateOnly? Day, TimeOnly? Time = null, CaptureRepeat? Repeat = null, Guid[]? LabelIds = null, int? Priority = null, int? Minutes = null);

/// <summary>
/// Quick capture (docs/DECISIONS.md, 2026-12-04), pure: one line becomes a title and the marks it names, and nothing else is guessed. <c>#area</c> is an area the person may use, by name,
/// <c>@label</c> a label the person may use (several are allowed), <c>+person</c> a person of the household by name (a name of several words is matched as a whole, the longest first, for areas and labels too),
/// <c>!1</c>, <c>!2</c>, <c>!3</c> the priority (1 high, 2 normal, 3 low; the first counts). The old <c>@person</c> still names a person, but only where no label of that name exists. A day word is <c>today</c>, <c>tomorrow</c>, <c>heute</c>,
/// <c>morgen</c>, a weekday name in German or English, full or short (<c>Fr</c>, <c>fri</c>; <c>Do.</c>, <c>So.</c>, <c>sun.</c> only with a dot, as they are words too) (the next such day, never today), <c>d.m.</c> (the next such day, today included) or <c>yyyy-mm-dd</c>. The first of each kind counts; a
/// mark that matches nothing (<c>#x</c>, <c>@x</c>, <c>31.2.</c>) stays in the title. A person named by <c>+</c> (or the old <c>@</c>) makes the item the household's, so then only a household area counts.
/// A time of day is <c>18:00</c>, <c>18 Uhr</c>, <c>18:30 Uhr</c>, <c>um 18:30</c>, <c>6pm</c>, <c>6am</c>, <c>6:30 pm</c> (a separate "am" is not a time: it is the German word), <c>at 6pm</c>; a repeat is <c>täglich</c>/<c>daily</c>, <c>wöchentlich</c>/<c>weekly</c>, <c>monatlich</c>/<c>monthly</c>,
/// <c>jeden Tag</c>/<c>every day</c> (and week, month), <c>alle 3 Tage</c>/<c>every 3 days</c> (weeks, months), and <c>jeden Mo und Do</c>/<c>every monday and thursday</c> (weekday names of that language, full or short, joined by und/and/comma; "every so often" is no repeat).
/// More repeats: <c>werktags</c>/<c>jeden Werktag</c>/<c>weekdays</c>/<c>every weekday</c> (Monday to Friday) and <c>jeden Monat am 1.</c>/<c>every month on the 1st</c> (every month, the first day the next such day of the month).
/// <c>jeden 2. Montag</c>/<c>jeden zweiten Montag</c>/<c>every 2nd monday</c>/<c>every second monday</c>/<c>every other monday</c> is every 2 weeks from the next such day (3 to 8 as numbers: <c>jeden 3. Mo</c>).
/// "Am 2. Montag im Monat" / "every 2nd monday of the month" is not understood: <see cref="Todo.Data.Rule"/> has no "n-th weekday of the month", so it stays in the title. A size is <c>30min</c>, <c>30 min</c>, <c>2h</c>, <c>1,5 h</c>, <c>90 Minuten</c>, <c>2 Stunden</c>, <c>2 hours</c>
/// (1 to 600 minutes; more or less stays in the title). A part of the day is a time: <c>morgens</c> 08:00, <c>mittags</c> 12:00, <c>abends</c> 18:00 (English <c>in the morning</c>, <c>at noon</c>, <c>in the evening</c>).
/// A time without a day and without a repeat means today (a time needs a day to mean anything). Nothing is dropped from the title but what was understood (a German "am" right before the day word that was taken goes with it: "am Montag").
/// </summary>
public static class Capture
{
    private static readonly string[][] Weekdays =
    [
        ["monday", "montag"], ["tuesday", "dienstag"], ["wednesday", "mittwoch"], ["thursday", "donnerstag"], ["friday", "freitag"], ["saturday", "samstag"], ["sunday", "sonntag"],
    ];

    // short names that stand for a day on their own: "Fr 10 Uhr", "fri 6pm"; "do", "so" and "sun" are words too, so they count only with a dot
    private static readonly string[][] ShortDays =
    [
        ["mo", "mo.", "mon", "mon."], ["di", "di.", "tue", "tue.", "tues"], ["mi", "mi.", "wed", "wed."], ["do.", "thu", "thu.", "thur", "thurs"],
        ["fr", "fr.", "fri", "fri."], ["sa", "sa.", "sat", "sat."], ["so.", "sun."],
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
        int? minutes = null;
        DateOnly? repeatStart = null;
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
            if (!used[i] && Repeat(words, i, used, today) is { } r) { repeat = r.Repeat; repeatStart = r.Start; for (var k = 0; k < r.Words; k++) used[i + k] = true; }
        for (var i = 0; i < words.Length && time is null; i++)
            if (!used[i] && TimeAt(words, i, used) is { } t) { time = t.Time; for (var k = 0; k < t.Words; k++) used[i + k] = true; }
        for (var i = 0; i < words.Length && day is null; i++)
            if (!used[i] && !AfterOrdinal(words, i) && !OfTheMonth(words, i) && Day(words[i], today) is { } d) { day = d; used[i] = true; if (i > 0 && !used[i - 1] && words[i - 1].Equals("am", StringComparison.OrdinalIgnoreCase)) used[i - 1] = true; }      // the German "am" right before the day goes with it (am Montag); elsewhere it stays
        for (var i = 0; i < words.Length && minutes is null; i++)
            if (!used[i] && Size(words, i, used) is { } s) { minutes = s.Minutes; for (var k = 0; k < s.Words; k++) used[i + k] = true; }
        day ??= repeatStart;
        if (time is not null && day is null && repeat is null) day = today;
        var title = string.Join(' ', words.Where((_, i) => !used[i]));
        return new Captured(title, area, person, day, time, repeat, labelIds?.ToArray(), priority, minutes);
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
    private static (CaptureRepeat Repeat, int Words, DateOnly? Start)? Repeat(string[] words, int at, bool[] used, DateOnly today)
    {
        bool Free(int k) => at + k < words.Length && !used[at + k];
        var w0 = words[at].ToLowerInvariant();
        switch (w0)
        {
            case "täglich" or "taeglich" or "daily" or "everyday": return (new CaptureRepeat("every", 1, "day", 0), 1, null);
            case "wöchentlich" or "woechentlich" or "weekly": return (new CaptureRepeat("every", 1, "week", 0), 1, null);
            case "monatlich" or "monthly": return (new CaptureRepeat("every", 1, "month", 0), 1, null);
            case "werktags" or "werktäglich" or "werktaeglich" or "workdays" or "weekdays": return (new CaptureRepeat("weekdays", 1, "week", 31), 1, null);
        }
        string Low(int k) => at + k < words.Length && !used[at + k] ? words[at + k].ToLowerInvariant().TrimEnd(',') : "";
        // "am 1. jedes Monats", "on the 1st of every month"
        var lead = w0 is "am" && Low(1) is var d1 && MonthDay(d1) is { } dayA && Low(2) is "jedes" or "jeden" && Low(3) is "monats" or "monat" ? (Words: 4, Day: dayA)
            : w0 is "on" && Low(1) == "the" && MonthDay(Low(2)) is { } dayB && Low(3) == "of" && Low(4) is "every" or "each" && Low(5) == "month" ? (Words: 6, Day: dayB) : (Words: 0, Day: 0);
        if (lead.Words > 0 && NextMonthDay(lead.Day, today) is { } on) return (new CaptureRepeat("every", 1, "month", 0), lead.Words, on);
        // "am ersten Montag (im Monat)", "on the first Monday (of the month)", "jeden ersten Montag im Monat", "jeden Monat am ersten Montag"
        if (NthRepeat(words, at, used, today) is { } nth) return nth;
        if (w0 is not ("jeden" or "jede" or "alle" or "every" or "jedes") || !Free(1)) return null;
        var w1 = words[at + 1].ToLowerInvariant();
        if (w0 is "jedes" or "every" && w1 is "jahr" or "year") return (new CaptureRepeat("every", 12, "month", 0), 2, null);
        if (w0 is "alle" or "every" && int.TryParse(w1, NumberStyles.None, CultureInfo.InvariantCulture, out var years) && years is >= 1 and <= 30 && Low(2) is "jahre" or "jahren" or "years")
            return (new CaptureRepeat("every", 12 * years, "month", 0), 3, null);
        if (w0 is "jeden" or "jede" or "every" && w1 is "werktag" or "workday" or "weekday") return (new CaptureRepeat("weekdays", 1, "week", 31), 2, null);
        if (w0 is "jeden" or "every" && w1 is "monat" or "month" && Free(2) && words[at + 2].ToLowerInvariant() is "am" or "on")
        {
            var k = 3;
            if (Free(k) && words[at + k].Equals("the", StringComparison.OrdinalIgnoreCase)) k++;
            if (Free(k + 1) && OfTheMonth(words, at + k + 1)) return null;      // "jeden Monat am 2. Montag": the second Monday, not the 2nd
            if (Free(k) && MonthDay(words[at + k]) is { } dom && NextMonthDay(dom, today) is { } start) return (new CaptureRepeat("every", 1, "month", 0), k + 1, start);
        }
        if (w0 is "jeden" or "jede" or "every")
        {
            if (w1 is "tag" or "day") return (new CaptureRepeat("every", 1, "day", 0), 2, null);
            if (w1 is "woche" or "week") return (new CaptureRepeat("every", 1, "week", 0), 2, null);
            if (w1 is "monat" or "month") return (new CaptureRepeat("every", 1, "month", 0), 2, null);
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
            if (unit is not null) return (new CaptureRepeat("every", n, unit, 0), 3, null);
        }
        // "jeden 2. Montag", "every other monday": every n weeks from the next such day; "... im Monat" and a second weekday are not this rule
        if (w0 is "jeden" or "every" && Free(2) && WeeksOf(w1, w0 is "jeden") is { } weeks && WeekdayOf(words[at + 2], w0 is "jeden") is var wd and >= 0
            && !OfTheMonth(words, at + 2) && !(Free(4) && words[at + 3].ToLowerInvariant() is "und" or "and" or "&" && WeekdayOf(words[at + 4], w0 is "jeden") >= 0)
            && !(words[at + 2].EndsWith(',') && Free(3) && WeekdayOf(words[at + 3], w0 is "jeden") >= 0))
            return (new CaptureRepeat("every", weeks, "week", 0), 3, Day(WeekdayNamesEn[wd][0], today));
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
            if (bits != 0) return (new CaptureRepeat("weekdays", 1, "week", bits), k, null);
        }
        return null;
    }

    /// <summary>
    /// The first repeat of a text that is meant to be nothing but a repeat (the field "Hineinschreiben"), with the day it names and every word that is not part of it: nothing written is dropped in silence. Null: no repeat in it.
    /// </summary>
    internal static (CaptureRepeat Repeat, DateOnly? Start, string Left)? ReadRepeat(string? text, DateOnly today)
    {
        var words = (text ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var used = new bool[words.Length];
        for (var i = 0; i < words.Length; i++)
        {
            if (Repeat(words, i, used, today) is not { } r) continue;
            for (var k = 0; k < r.Words; k++) used[i + k] = true;
            var left = string.Join(' ', words.Where((_, w) => !used[w]));
            var start = r.Start;
            // a day beside it ("ab Freitag" is not understood, "Freitag" and "morgen" are) is where it starts
            var rest = Parse(left, today, [], []);
            if (left.Length > 0 && rest is { Title: "", Day: { } day, Time: null, Repeat: null, Priority: null, Minutes: null }) (left, start) = ("", day);
            return (r.Repeat, start, left);
        }
        return null;
    }

    /// <summary>The n-th weekday of a month as a repeat. Without "im Monat" / "of the month" it counts only when it starts with "am" / "on the" and an ordinal word of the first to the last.</summary>
    private static (CaptureRepeat Repeat, int Words, DateOnly? Start)? NthRepeat(string[] words, int at, bool[] used, DateOnly today)
    {
        string Low(int k) => at + k < words.Length && !used[at + k] ? words[at + k].ToLowerInvariant().TrimEnd(',') : "";
        var k = 0;
        var monthly = false;
        var months = 1;
        // "alle 2 Monate am ersten Montag", "every 3 months on the last Friday"
        if (Low(0) is "alle" or "every" && int.TryParse(Low(1), NumberStyles.None, CultureInfo.InvariantCulture, out var every) && every is >= 1 and <= 365 && Low(2) is "monate" or "monaten" or "monat" or "months" or "month")
        {
            (k, monthly, months) = (3, true, every);
        }
        else if (Low(0) is "jeden" or "every" && Low(1) is "monat" or "month") { k = 2; monthly = true; }
        var german = Low(0) is "am" or "jeden" or "alle";
        if (Low(k) is "am") { k++; german = true; }
        else if (Low(k) is "on" && Low(k + 1) is "the") { k += 2; german = false; }
        else if (Low(k) is "jeden" or "every") { german = Low(k) == "jeden"; k++; }
        else return null;
        var nth = Low(k).TrimEnd('.') switch
        {
            "ersten" or "first" or "1st" => 1, "zweiten" or "second" or "2nd" => 2, "dritten" or "third" or "3rd" => 3, "vierten" or "fourth" or "4th" => 4, "letzten" or "last" => 5,
            "1" => 1, "2" => 2, "3" => 3, "4" => 4, _ => 0,
        };
        if (nth == 0 || Low(k + 1) is not { Length: > 0 } name || WeekdayOf(name, german) is var wd && wd < 0) return null;
        var end = k + 2;
        if (Low(end) is "im" or "des" && Low(end + 1).TrimEnd('.') is "monat" or "monats") { end += 2; monthly = true; }
        else if (Low(end) is "jedes" or "jeden" && Low(end + 1) is "monats" or "monat") { end += 2; monthly = true; }
        else if (Low(end) is "of" && Low(end + 1) is "the" or "each" or "every" && Low(end + 2).TrimEnd('.') == "month") { end += 3; monthly = true; }
        // "jeden zweiten Montag" is every two weeks; only with the month said it is the second Monday of it
        if (!monthly && Low(0) is "jeden" or "every") return null;
        var start = Recurrence.NthWeekday(today, nth, wd);
        if (start < today) start = Recurrence.NthWeekday(today.AddMonths(1), nth, wd);
        return (new CaptureRepeat("every", months, "month", Recurrence.NthCode(nth, wd)), end, start);
    }

    /// <summary>The weeks between two such weekdays that the word after "jeden" / "every" says: "2." to "8." ("2nd" to "8th"), "zweiten", "second", "other"; null otherwise.</summary>
    private static int? WeeksOf(string word, bool german) =>
        (german ? word is "zweiten" : word is "second" or "other") ? 2 : MonthDay(word) is { } n and >= 2 and <= 8 ? n : null;

    /// <summary>True for a word that follows "every 2nd" / "jeden 2." and was not taken as a repeat: its weekday name is not a day either.</summary>
    private static bool AfterOrdinal(string[] words, int i) =>
        i >= 2 && words[i - 2].ToLowerInvariant() is "jeden" or "jede" or "every" && (MonthDay(words[i - 1]) is not null || words[i - 1].ToLowerInvariant() is "zweiten" or "second" or "other");

    /// <summary>True for a weekday followed by "im Monat" / "of the month", or after "am 2." / "on the 2nd": the n-th weekday of a month, which is no rule here.</summary>
    private static bool OfTheMonth(string[] words, int i)
    {
        string At(int k) => k < words.Length ? words[k].ToLowerInvariant().TrimEnd(',', '.') : "";
        if (WeekdayOf(words[i], true) < 0 && WeekdayOf(words[i], false) < 0) return false;
        if (i >= 2 && MonthDay(words[i - 1]) is <= 5 && At(i - 2) is "am" or "on" or "the") return true;
        return At(i + 1) is "im" or "des" && At(i + 2) is "monat" or "monats"
            || At(i + 1) is "of" && (At(i + 2) is "month" || At(i + 2) is "the" or "each" or "every" or "a" && At(i + 3) is "month");
    }

    /// <summary>The day of the month a word names: "1.", "15.", "1st", "2nd", "3rd", "4th" (1 to 31); null otherwise.</summary>
    private static int? MonthDay(string word)
    {
        var w = word.ToLowerInvariant().TrimEnd(',');
        var cut = 0;
        while (cut < w.Length && char.IsAsciiDigit(w[cut])) cut++;
        if (cut is 0 or > 2 || w[cut..] is not ("." or "st" or "nd" or "rd" or "th")) return null;
        var n = int.Parse(w[..cut], CultureInfo.InvariantCulture);
        return n is >= 1 and <= 31 ? n : null;
    }

    /// <summary>The next day (today included) that is the <paramref name="dom"/>-th of a month; a short month is skipped.</summary>
    private static DateOnly? NextMonthDay(int dom, DateOnly today)
    {
        for (var m = 0; m < 14; m++)
        {
            var first = new DateOnly(today.Year, today.Month, 1).AddMonths(m);
            if (dom <= DateTime.DaysInMonth(first.Year, first.Month) && new DateOnly(first.Year, first.Month, dom) is var d && d >= today) return d;
        }
        return null;
    }

    /// <summary>The size the words from <paramref name="at"/> on say, in minutes (1 to 600), with how many words; null when they say none.</summary>
    private static (int Minutes, int Words)? Size(string[] words, int at, bool[] used)
    {
        var w = words[at].ToLowerInvariant().TrimEnd(',');
        var cut = 0;
        while (cut < w.Length && (char.IsAsciiDigit(w[cut]) || w[cut] is ',' or '.')) cut++;
        if (cut == 0 || !char.IsAsciiDigit(w[0]) || !char.IsAsciiDigit(w[cut - 1])) return null;
        var suffix = w[cut..];
        var count = 1;
        if (suffix.Length == 0 && at + 1 < words.Length && !used[at + 1]) { suffix = words[at + 1].ToLowerInvariant().TrimEnd(',', '.'); count = 2; }
        var factor = suffix switch
        {
            "min" or "mins" or "minute" or "minuten" or "minutes" => 1,
            "h" or "std" or "stunde" or "stunden" or "hour" or "hours" or "hr" or "hrs" => 60,
            _ => 0,
        };
        if (factor == 0 || !decimal.TryParse(w[..cut].Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
        var minutes = decimal.Round(value * factor, MidpointRounding.AwayFromZero);
        return minutes is >= 1 and <= 600 ? ((int)minutes, count) : null;
    }

    /// <summary>The time of day the words from <paramref name="at"/> on say (with an "um" or "at" before it), and how many words; null when they say none.</summary>
    private static (TimeOnly Time, int Words)? TimeAt(string[] words, int at, bool[] used)
    {
        switch (words[at].ToLowerInvariant().TrimEnd(','))
        {
            case "morgens": return (new TimeOnly(8, 0), 1);
            case "mittags": return (new TimeOnly(12, 0), 1);
            case "abends": return (new TimeOnly(18, 0), 1);
        }
        if (at + 2 < words.Length && !used[at + 1] && !used[at + 2] && words[at].Equals("in", StringComparison.OrdinalIgnoreCase) && words[at + 1].Equals("the", StringComparison.OrdinalIgnoreCase))
        {
            if (words[at + 2].TrimEnd(',').Equals("morning", StringComparison.OrdinalIgnoreCase)) return (new TimeOnly(8, 0), 3);
            if (words[at + 2].TrimEnd(',').Equals("evening", StringComparison.OrdinalIgnoreCase)) return (new TimeOnly(18, 0), 3);
        }
        if (at + 1 < words.Length && !used[at + 1] && words[at].Equals("at", StringComparison.OrdinalIgnoreCase) && words[at + 1].TrimEnd(',').Equals("noon", StringComparison.OrdinalIgnoreCase)) return (new TimeOnly(12, 0), 2);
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
            if (w == Weekdays[d][0] || w == Weekdays[d][1] || Array.IndexOf(ShortDays[d], w) >= 0)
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
