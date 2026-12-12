using Todo.Data;

namespace Todo.Logic;

/// <summary>One day of Upcoming: the day and the open items due on it (a chore's next occurrence included), late ones never (they stand on Today).</summary>
public sealed record UpcomingDay(DateOnly Day, TodayRow[] Rows);

/// <summary>What Upcoming shows: the week strip of the first day, the day groups, and the numbers the menu badges and Today's folded line need.</summary>
public sealed record UpcomingView(DateOnly Today, DateOnly Start, PlanDay[] Strip, UpcomingDay[] Days, int TodayOpen, int Ahead, bool Capped, int Inbox = 0);

/// <summary>
/// Upcoming (slice C of docs/PLAN-daily-use.md), computed in memory from the open items like <see cref="TodayPlan"/>: the days from <c>start</c> on, each with the items due on it. A chore comes on the day of its next
/// occurrence and on the days after that if each were done on its day (<see cref="TodayPlan.DueDays"/>). Pure.
/// </summary>
public static class UpcomingPlan
{
    /// <summary>How many days one page shows.</summary>
    public const int Span = 14;

    /// <summary>At most this many rows on the whole page, the first days first (PERF-04: a row with its form costs about 1.8 kB); the page says so when it cuts.</summary>
    public const int MaxPageRows = 80;

    /// <summary>The days after today that "Demnächst · n" on Today and the badge count.</summary>
    public const int AheadDays = 7;

    /// <summary>The first day of the window: the one asked for, but never before today (nothing is open in the past) and never more than a year ahead.</summary>
    public static DateOnly Start(DateOnly today, DateOnly? asked) =>
        asked is { } d ? (d < today ? today : d.DayNumber - today.DayNumber > 366 ? today : d) : today;

    /// <summary>How many items are due in the <see cref="AheadDays"/> days after today (each day an item stands on counts once).</summary>
    public static int Ahead(IReadOnlyList<ItemRow> items, DateOnly today)
    {
        var n = 0;
        foreach (var i in items) n += TodayPlan.DueDays(i, today, today.AddDays(1), today.AddDays(AheadDays)).Count();
        return n;
    }

    public static UpcomingView Plan(IReadOnlyList<ItemRow> items, DateOnly today, DateOnly start, bool capped, Guid me = default, RotationBook? book = null, int inbox = 0)
    {
        book ??= RotationBook.Empty;
        var end = start.AddDays(Span - 1);
        var rows = new List<TodayRow>[Span];
        for (var k = 0; k < Span; k++) rows[k] = [];
        var monday = ItemStats.Monday(start);
        var counts = new int[7];
        var todayOpen = 0;
        foreach (var i in items)
        {
            if (TodayPlan.Due(i) is not { } due) continue;
            foreach (var d in TodayPlan.DueDays(i, today, today < monday ? today : monday, end > monday.AddDays(6) ? end : monday.AddDays(6)))
            {
                var turn = TodayPlan.Turn(i, book, d);
                var mine = turn.Id is not { } who || who == me;
                if (d == today && mine) todayOpen++;
                if (d >= monday && d <= monday.AddDays(6) && mine) counts[d.DayNumber - monday.DayNumber]++;
                // a late chore stands on Today; here it shows once, on its next day (not again today as late)
                if (d == today && due < today && i.Rule is not null) continue;
                if (d >= start && d <= end) rows[d.DayNumber - start.DayNumber].Add(new TodayRow(i, d == today && due < today ? due : d, d == today && due < today ? today.DayNumber - due.DayNumber : 0, null, turn.Id, turn.Name));
            }
        }
        var strip = new PlanDay[7];
        for (var k = 0; k < 7; k++) strip[k] = new PlanDay(monday.AddDays(k), counts[k], monday.AddDays(k) == today, monday.AddDays(k) == start);
        var days = new UpcomingDay[Span];
        var room = MaxPageRows;
        for (var k = 0; k < Span; k++)
        {
            var list = rows[k];
            list.Sort(static (a, b) =>
            {
                if (a.LateDays != b.LateDays) return b.LateDays.CompareTo(a.LateDays);
                if (a.Item.Time != b.Item.Time) return a.Item.Time is null ? 1 : b.Item.Time is null ? -1 : a.Item.Time.Value.CompareTo(b.Item.Time.Value);
                return string.Compare(a.Item.Title, b.Item.Title, StringComparison.CurrentCultureIgnoreCase);
            });
            if (list.Count > TodayPlan.MaxRows) { list.RemoveRange(TodayPlan.MaxRows, list.Count - TodayPlan.MaxRows); capped = true; }
            if (list.Count > room) { list.RemoveRange(room, list.Count - room); capped = true; }
            room -= list.Count;
            days[k] = new UpcomingDay(start.AddDays(k), [.. list]);
        }
        return new UpcomingView(today, start, strip, days, todayOpen, Ahead(items, today), capped, inbox);
    }
}
