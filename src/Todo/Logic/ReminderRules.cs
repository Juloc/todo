using Todo.Data;

namespace Todo.Logic;

/// <summary>One reminder to send: the item, its kind (<see cref="ReminderRules.Due"/> or <see cref="ReminderRules.Turn"/>) and the occurrence it is for (what makes it "once": the day it is due, or the day of the tick that gave the turn).</summary>
public sealed record ReminderPick(ItemRow Item, string Kind, DateOnly Occurrence, int Minute = -1);

/// <summary>
/// Who is reminded of what, and when (docs/ARCHITECTURE.md, section 10), pure: the numbers in, the picks out. A "due" reminder is for an item of the person (given to them, their turn in a rotation, or nobody's in particular:
/// exactly the open rows of their Today) that is due TODAY (not a late one: the late ones show on Today) and has not been ticked, from the person's reminder time on. A "turn" reminder is for a rotating chore whose turn has just
/// moved to the person: somebody else ticked it within the last day and the rotation now says it is the person's turn; it does not wait for the reminder time.
/// A "time" reminder is for an item of today that has a time of day: at that minute, whatever the person's reminder time is. An item with "no reminder" never sends any of them.
/// </summary>
public static class ReminderRules
{
    public const string Due = "due", Turn = "turn", Time = "time";

    /// <summary>07:30, the minute of the day a person gets their reminder until they choose another.</summary>
    public const int DefaultMinute = 7 * 60 + 30;

    /// <summary>How long a tick counts as "has just moved the turn".</summary>
    public static readonly TimeSpan TurnWindow = TimeSpan.FromHours(36);

    /// <summary>At most this many reminders for one person in one round (the hub has limits of its own; this keeps a faulty rule from queueing hundreds).</summary>
    public const int MaxPerRound = 200;

    /// <summary>How long after their time a person is still reminded (the app may have been down); a task put on today later than this is no news to who is using the app.</summary>
    public const int Window = 120;

    /// <summary>How long after its own time an item is still reminded of: long enough for a restart, short enough that a time typed in for this morning says nothing.</summary>
    public const int TimeWindow = 15;

    public static bool TimeHasCome(int minute, int at) => minute >= at && minute < at + Window;

    /// <summary>The person's day and minute of the day in <paramref name="zone"/>.</summary>
    public static (DateOnly Day, int Minute) Local(DateTimeOffset now, TimeZoneInfo zone)
    {
        var t = TimeZoneInfo.ConvertTime(now, zone);
        return (DateOnly.FromDateTime(t.DateTime), t.Hour * 60 + t.Minute);
    }

    public static IReadOnlyList<ReminderPick> Pick(IReadOnlyList<ItemRow> items, TodayView today, RotationBook book, Guid me, DateOnly day, int minute, bool timeHasCome, ISet<Guid> silent, ISet<Guid> turned)
    {
        var picks = new List<ReminderPick>();
        foreach (var i in items)
        {
            if (!i.Rotates || i.State != "open" || i.Paused || silent.Contains(i.Id) || !turned.Contains(i.Id) || i.LastDoneOn is not { } last) continue;
            if (last < day.AddDays(-1)) continue;
            var due = TodayPlan.Due(i);
            if (due is null || TodayPlan.Turn(i, book, due.Value < day ? day : due.Value).Id != me) continue;
            picks.Add(new ReminderPick(i, Turn, last));
        }
        foreach (var r in today.Rows)
            if (r.LateDays == 0 && r.Due == day && r.Item.Time is { } t && !silent.Contains(r.Item.Id))
            {
                var at = t.Hour * 60 + t.Minute;
                if (minute >= at && minute < at + TimeWindow) picks.Add(new ReminderPick(r.Item, Time, day, at));
            }
        if (timeHasCome)
            foreach (var r in today.Rows)
                if (r.LateDays == 0 && r.Due == day && !silent.Contains(r.Item.Id)) picks.Add(new ReminderPick(r.Item, Due, day));
        return picks.Count > MaxPerRound ? picks.GetRange(0, MaxPerRound) : picks;
    }
}
