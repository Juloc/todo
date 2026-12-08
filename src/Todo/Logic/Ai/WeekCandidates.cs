using Todo.Data;
using Todo.Logic;

namespace Todo.Ai;

/// <summary>An open item as the weekly card looks at it: its rule or one-off day, when it was made and last touched, and what its history says.</summary>
public sealed record WeekItem(Guid Id, string Title, Rule? Rule, DateOnly? StartsOn, DateOnly? DueOn, DateOnly Created, DateOnly Touched, DateOnly? LastDone, DateOnly? LastDue);

/// <summary>An item the weekly card points at: why ("late" or "lying") and for how many days.</summary>
public sealed record WeekPick(Guid ItemId, string Title, string Reason, int Days);

/// <summary>
/// What has been lying around (docs/DECISIONS.md, 2026-12-08), pure: the AI picks nothing. A one-off task is "late" when its day is two weeks past, and "lying" when it has no day and nobody made it, changed it or ticked a line of it for four weeks.
/// A chore is "late" when it is overdue by more than two weeks and by more than its own gap (a weekly chore that is three weeks late is skipped again and again; a yearly one is not). The most days first, at most <see cref="Max"/>.
/// </summary>
public static class WeekCandidates
{
    public const int Max = 5, LateDays = 14, LyingDays = 28;

    public static IReadOnlyList<WeekPick> Pick(IEnumerable<WeekItem> items, DateOnly today)
    {
        var picks = new List<WeekPick>();
        foreach (var i in items)
        {
            if (i.Rule is { } rule)
            {
                var next = Recurrence.Next(rule, i.StartsOn ?? i.Created, i.LastDone, i.LastDue);
                var late = today.DayNumber - next.DayNumber;
                var gap = rule.Kind == "weekdays" ? 7 : Recurrence.Add(today, rule.N, rule.Unit).DayNumber - today.DayNumber;
                if (late >= LateDays && late > gap) picks.Add(new WeekPick(i.Id, i.Title, "late", late));
            }
            else if (i.DueOn is { } due)
            {
                if (today.DayNumber - due.DayNumber >= LateDays) picks.Add(new WeekPick(i.Id, i.Title, "late", today.DayNumber - due.DayNumber));
            }
            else if (today.DayNumber - i.Created.DayNumber >= LyingDays && today.DayNumber - i.Touched.DayNumber >= LyingDays)
                picks.Add(new WeekPick(i.Id, i.Title, "lying", today.DayNumber - i.Touched.DayNumber));
        }
        return picks.OrderByDescending(p => p.Days).ThenBy(p => p.Title, StringComparer.Ordinal).ThenBy(p => p.ItemId).Take(Max).ToList();
    }

    /// <summary>The Monday of the week a day is in: the first day of the person's week (docs/DECISIONS.md, 2026-12-04: the strip starts on Monday).</summary>
    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-Recurrence.DayBit(day));
}
