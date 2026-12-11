using Todo.Data;

namespace Todo.Logic;

/// <summary>The Eingang (inbox): what has no day and no area yet and so still needs a place (docs/PLAN-daily-use.md, "Small decisions").</summary>
public static class Inbox
{
    /// <summary>At most this many rows on the page (PERF-04); the count says how many there are.</summary>
    public const int MaxRows = 50;

    /// <summary>
    /// Whether an open item belongs in the Eingang: no day, no rule that brings it back, no area, not paused. The database asks the same (<c>ItemSql.InboxWhere</c>, together with the one visibility
    /// condition, so another person's private item never comes); this is the same rule in memory for the rows that came back.
    /// </summary>
    public static bool Matches(ItemRow i) => i.State == "open" && !i.Paused && i.DueOn is null && i.Rule is null && i.AreaName is null;
}
