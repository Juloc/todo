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
    /// The walk is bounded by <paramref name="to"/>, not by a count. A late item counts on <paramref name="today"/> (it is due today too) and not before.
    /// </summary>
    public static IEnumerable<DateOnly> DueDays(ItemRow i, DateOnly today, DateOnly from, DateOnly to)
    {
        if (Due(i) is not { } due) yield break;
        var day = due < today ? today : due;
        while (day <= to)
        {
            if (day >= from) yield return day;
            if (i.Rule is not { } r || i.StartsOn is not { } s) yield break;
            var next = Recurrence.Next(r, s, day, day);
            if (next <= day) yield break;
            day = next;
        }
    }

    /// <summary>
    /// The person an open item is for on <paramref name="day"/>: the one it is given to, or the next of its rotation (<paramref name="book"/>); null for everybody. A due day in the
    /// past counts as <paramref name="day"/> (a late chore is somebody's turn now).
    /// </summary>
    public static (Guid? Id, string? Name) Turn(ItemRow i, RotationBook book, DateOnly day)
    {
        if (i.AssigneeId is { } a) return (a, i.AssigneeName);
        if (i.Rotates && book.Next(i.Id, day) is { } seat) return (seat.User, seat.Name);
        return (null, null);
    }

    /// <summary>
    /// The coming occurrences of an item from <paramref name="today"/> to <paramref name="to"/> with their person: for a rotating chore the rotation advances one step per occurrence (the first is who is
    /// next now, the second the one after, and so on, skipping people away on that day); otherwise as <see cref="Turn"/>.
    /// </summary>
    public static List<(DateOnly Day, Guid? Id, string? Name)> Forecast(ItemRow i, RotationBook book, DateOnly today, DateOnly to)
    {
        var days = DueDays(i, today, today, to).ToList();
        var list = new List<(DateOnly, Guid?, string?)>(days.Count);
        var seq = i.AssigneeId is null && i.Rotates ? book.Sequence(i.Id, days) : null;
        for (var k = 0; k < days.Count; k++)
        {
            var (id, name) = seq is not null ? (seq[k]?.User, seq[k]?.Name) : Turn(i, book, days[k]);
            list.Add((days[k], id, name));
        }
        return list;
    }

    /// <summary>
    /// Today's strip and rows. An item that is another person's turn (<paramref name="me"/> is the caller) stands apart in <see cref="TodayView.Others"/> and counts neither in the strip nor in
    /// <see cref="TodayView.Open"/>; everything that is the person's own or nobody's in particular stays in <see cref="TodayView.Rows"/>.
    /// </summary>
    public static TodayView Plan(IReadOnlyList<ItemRow> all, IReadOnlyList<CompletionRow> weekDone, DateOnly today, DateOnly day, bool capped, Guid me = default, RotationBook? book = null, int inbox = 0)
    {
        book ??= RotationBook.Empty;
        var monday = ItemStats.Monday(day);
        var sunday = monday.AddDays(6);
        var counts = new int[7];
        foreach (var i in all)
            foreach (var (d, turnId, _) in Forecast(i, book, today, sunday))
                if (d >= monday && (turnId is not { } who || who == me)) counts[d.DayNumber - monday.DayNumber]++;
        var strip = new PlanDay[7];
        for (var k = 0; k < 7; k++) strip[k] = new PlanDay(monday.AddDays(k), counts[k], monday.AddDays(k) == today, monday.AddDays(k) == day);

        var rows = new List<TodayRow>();
        var otherRows = new List<TodayRow>();
        if (day >= today)
            foreach (var i in all)
            {
                if (Due(i) is not { } due) continue;
                var shownOn = due < today ? today : due;
                if (shownOn != day && !DueDays(i, today, day, day).Any()) continue;
                var turn = Forecast(i, book, today, day).Where(f => f.Day == day).Select(f => (f.Id, f.Name)).FirstOrDefault();
                var row = new TodayRow(i, due, day == today && due < today ? today.DayNumber - due.DayNumber : 0, null, turn.Id, turn.Name);
                if (turn.Id is { } who && who != me) otherRows.Add(row); else rows.Add(row);
            }
        var open_ = rows.Count;
        var othersOpen = otherRows.Count;
        if (rows.Count > MaxRows)
        {
            rows.Sort((a, b) => a.LateDays != b.LateDays ? b.LateDays.CompareTo(a.LateDays) : string.Compare(a.Item.Title, b.Item.Title, StringComparison.CurrentCultureIgnoreCase));
            rows.RemoveRange(MaxRows, rows.Count - MaxRows);
            capped = true;
        }
        otherRows.Sort((a, b) => a.LateDays != b.LateDays ? b.LateDays.CompareTo(a.LateDays) : string.Compare(a.Item.Title, b.Item.Title, StringComparison.CurrentCultureIgnoreCase));
        if (otherRows.Count > MaxRows) { otherRows.RemoveRange(MaxRows, otherRows.Count - MaxRows); capped = true; }
        var doneShown = 0;
        foreach (var c in weekDone)
            if (c.DoneOn == day && doneShown++ < MaxRows) rows.Add(new TodayRow(new ItemRow(c.ItemId, c.ItemTitle, true, c.AreaName, c.AreaIcon, c.Repeats ? new Rule("every", 1, "day", 0) : null, null, null, null, "done", false, 0, c.DoneOn, c.DueOn, Holds: c.Holds, StepOf: c.IsStep ? 1 : 0), c.DoneOn, 0, c));
        // late first (the latest the most), then due by title, then done by time
        rows.Sort((a, b) =>
        {
            var ga = a.Done is null ? (a.LateDays > 0 ? 0 : 1) : 2;
            var gb = b.Done is null ? (b.LateDays > 0 ? 0 : 1) : 2;
            if (ga != gb) return ga.CompareTo(gb);
            if (ga == 0 && a.LateDays != b.LateDays) return b.LateDays.CompareTo(a.LateDays);
            if (ga == 2) return a.Done!.DoneAt.CompareTo(b.Done!.DoneAt);
            if (a.Item.Time != b.Item.Time) return a.Item.Time is null ? 1 : b.Item.Time is null ? -1 : a.Item.Time.Value.CompareTo(b.Item.Time.Value);   // timed first, by the time; the rest by title
            return string.Compare(a.Item.Title, b.Item.Title, StringComparison.CurrentCultureIgnoreCase);
        });
        return new TodayView(today, day, strip, rows.ToArray(), open_, capped, otherRows.ToArray(), othersOpen, weekDone.Count, UpcomingPlan.Ahead(all, today), inbox);
    }
}
