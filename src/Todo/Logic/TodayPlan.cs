using Todo.Data;

namespace Todo.Logic;

/// <summary>
/// What Today shows, computed in memory from the two statements of <c>ReadToday</c>, since the due day is derived and SQL cannot count it (docs/ARCHITECTURE.md, section 6). Pure:
/// the open items, the completions of the week, the person's today and the day shown in; the strip and the rows of the day out.
/// </summary>
public static class TodayPlan
{
    /// <summary>At most this many open rows on one day (PERF-04: a row with its form costs about 1 kB); the rest are under All, and the page says so.</summary>
    public const int MaxRows = 50;

    /// <summary>The due day of an open item now: from its rule, or its one-off day. Null for a one-off item without a day ("some time") and for a paused one.</summary>
    public static DateOnly? Due(ItemRow i) =>
        i.Paused ? null : i.Rule is { } r && i.StartsOn is { } s ? Recurrence.Next(r, s, i.LastDoneOn, i.LastDueOn) : i.DueOn;

    /// <summary>
    /// The days in <paramref name="from"/>..<paramref name="to"/> on which an item is due: its next due day, then, for a rule, the days that would follow if each were done on its day.
    /// A late item counts on <paramref name="today"/> (it is due today too) and not before.
    /// </summary>
    public static IEnumerable<DateOnly> DueDays(ItemRow i, DateOnly today, DateOnly from, DateOnly to)
    {
        if (Due(i) is not { } due) yield break;
        var day = due < today ? today : due;
        for (var n = 0; n < 31 && day <= to; n++)
        {
            if (day >= from) yield return day;
            if (i.Rule is not { } r || i.StartsOn is not { } s) yield break;
            var next = Recurrence.Next(r, s, day, day);
            if (next <= day) yield break;
            day = next;
        }
    }

    public static TodayView Plan(IReadOnlyList<ItemRow> open, IReadOnlyList<CompletionRow> weekDone, DateOnly today, DateOnly day, bool capped)
    {
        var monday = ItemStats.Monday(day);
        var sunday = monday.AddDays(6);
        var counts = new int[7];
        foreach (var i in open)
            foreach (var d in DueDays(i, today, monday < today ? today : monday, sunday))
                counts[d.DayNumber - monday.DayNumber]++;
        var strip = new StripDay[7];
        for (var k = 0; k < 7; k++) strip[k] = new StripDay(monday.AddDays(k), counts[k], monday.AddDays(k) == today, monday.AddDays(k) == day);

        var rows = new List<TodayRow>();
        if (day >= today)
            foreach (var i in open)
            {
                if (Due(i) is not { } due) continue;
                var shownOn = due < today ? today : due;
                var isDue = shownOn == day || DueDays(i, today, day, day).Any();
                if (!isDue) continue;
                rows.Add(new TodayRow(i, due, day == today && due < today ? today.DayNumber - due.DayNumber : 0, null));
            }
        var open_ = rows.Count;
        if (rows.Count > MaxRows)
        {
            rows.Sort((a, b) => a.LateDays != b.LateDays ? b.LateDays.CompareTo(a.LateDays) : string.Compare(a.Item.Title, b.Item.Title, StringComparison.CurrentCultureIgnoreCase));
            rows.RemoveRange(MaxRows, rows.Count - MaxRows);
            capped = true;
        }
        var doneShown = 0;
        foreach (var c in weekDone)
            if (c.DoneOn == day && doneShown++ < MaxRows) rows.Add(new TodayRow(new ItemRow(c.ItemId, c.ItemTitle, true, null, null, null, null, null, null, "done", false, 0, c.DoneOn, c.DueOn), c.DoneOn, 0, c));
        // late first (the latest the most), then due by title, then done by time
        rows.Sort((a, b) =>
        {
            var ga = a.Done is null ? (a.LateDays > 0 ? 0 : 1) : 2;
            var gb = b.Done is null ? (b.LateDays > 0 ? 0 : 1) : 2;
            if (ga != gb) return ga.CompareTo(gb);
            if (ga == 0 && a.LateDays != b.LateDays) return b.LateDays.CompareTo(a.LateDays);
            if (ga == 2) return a.Done!.DoneAt.CompareTo(b.Done!.DoneAt);
            return string.Compare(a.Item.Title, b.Item.Title, StringComparison.CurrentCultureIgnoreCase);
        });
        return new TodayView(today, day, strip, rows.ToArray(), open_, capped);
    }
}
