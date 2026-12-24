namespace Todo.Logic;

/// <summary>The blocks of "Aufräumen" by age (docs/ARCHITECTURE.md, section 6). Pure.</summary>
public static class TidyBlocks
{
    public const string Week = "week", Month = "month", Quarter = "quarter", Older = "older", Repeat = "repeat";

    /// <summary>The block of an overdue item: every repeating one is in <see cref="Repeat"/>, whatever its age; a one-off one by how many days it is late.</summary>
    public static string Of(int lateDays, bool repeats) =>
        repeats ? Repeat : lateDays <= 7 ? Week : lateDays <= 31 ? Month : lateDays <= 92 ? Quarter : Older;

    /// <summary>The next Monday after <paramref name="today"/>: on a Monday the one in a week.</summary>
    public static DateOnly NextMonday(DateOnly today) => today.AddDays(7 - Recurrence.DayBit(today));
}
