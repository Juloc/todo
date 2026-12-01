namespace Todo.Data;

/// <summary>How an item comes back (docs/ARCHITECTURE.md, section 4). Kind: after, every, weekdays. Days: weekdays as bits, Monday = 1 … Sunday = 64.</summary>
public sealed record Rule(string Kind, int N, string Unit, int Days)
{
    public static readonly string[] Kinds = ["after", "every", "weekdays"];
    public static readonly string[] Units = ["day", "week", "month"];
}

/// <summary>An area: the household's (no owner) or one person's.</summary>
public sealed record AreaRow(Guid Id, string Name, string Icon, bool Household, int Items);

/// <summary>
/// An open item as Today and the list need it: its rule (or its one-off day), its area, and what its history says (the newest day done, the newest due day a completion settled).
/// <see cref="Rule"/> is null for a one-off item.
/// </summary>
public sealed record ItemRow(
    Guid Id, string Title, bool Household, string? AreaName, string? AreaIcon,
    Rule? Rule, DateOnly? StartsOn, DateOnly? DueOn, int? Minutes, string State, bool Paused, int Version,
    DateOnly? LastDoneOn, DateOnly? LastDueOn);

/// <summary>One completion as a page shows it: when, by whom (null when that account is gone), and how it was entered.</summary>
public sealed record CompletionRow(Guid Id, Guid ItemId, string ItemTitle, DateOnly DoneOn, DateTimeOffset DoneAt, DateOnly? DueOn, Guid? DoneBy, string? DoneByName, string Source);

/// <summary>What one day of the week strip says: the day, how many things are due on it, whether it is today and whether it is the day shown.</summary>
public readonly record struct StripDay(DateOnly Day, int Due, bool IsToday, bool IsShown);

/// <summary>A row of Today: an item due on the day shown (late when its due day was before today), or a completion of that day (done).</summary>
public sealed record TodayRow(ItemRow Item, DateOnly Due, int LateDays, CompletionRow? Done);

/// <summary>Today: the person's today, the day shown, the seven days of its week, the rows of the day (late first, then due, then done).</summary>
public sealed record TodayView(DateOnly Today, DateOnly Day, StripDay[] Strip, TodayRow[] Rows, int Open, bool Capped);

/// <summary>One square of the year: the week starting on <see cref="Monday"/>, and the tone of who did it most that week (0: not done, 1 to 3: a person of the legend).</summary>
public readonly record struct WeekSquare(DateOnly Monday, int Tone, int Times);

/// <summary>A person of the year's legend: the tone, the name (null: an account that is gone) and how often in the year; <see cref="Others"/>: everybody after the first tones together.</summary>
public sealed record LegendEntry(int Tone, string? Name, int Times, bool Others = false);

/// <summary>One item with its numbers: the next due day, last done, the usual gap, the last 30 days, the year as 52 squares with its legend, and the newest completions.</summary>
public sealed record ItemView(
    ItemRow Item, string Note, Guid? AreaId, DateOnly Today, DateOnly? Due, int LateDays,
    CompletionRow? Last, double? UsualGap, int Last30, int Total, WeekSquare[] Weeks, LegendEntry[] Legend, CompletionRow[] History, bool Mine);
