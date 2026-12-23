using Base.Ui;

namespace Todo.Data;

/// <summary>How an item comes back (docs/ARCHITECTURE.md, section 4). Kind: after, every, weekdays. Days: weekdays as bits, Monday = 1 … Sunday = 64.</summary>
public sealed record Rule(string Kind, int N, string Unit, int Days)
{
    public static readonly string[] Kinds = ["after", "every", "weekdays"];
    public static readonly string[] Units = ["day", "week", "month"];
}

/// <summary>An area: the household's (no owner) or one person's.</summary>
public sealed record AreaRow(Guid Id, string Name, string Icon, bool Household, int Items);

/// <summary>A label: the household's (no owner) or one person's. <see cref="Colour"/> is 0 to 9, the base's category colours (<c>cat-0</c> to <c>cat-9</c>); <see cref="Items"/> counts the items the reader sees with it.</summary>
public sealed record LabelRow(Guid Id, string Name, int Colour, bool Household, int Items);

/// <summary>One label on one item, as a row shows it (only a label the reader may use ever comes back; <see cref="Colour"/> as in <see cref="LabelRow"/>).</summary>
public sealed record ItemLabel(Guid ItemId, Guid LabelId, string Name, int Colour, bool Household);

/// <summary>
/// An open item as Today and the list need it: its rule (or its one-off day), its area, and what its history says (the newest day done, the newest due day a completion settled).
/// <see cref="Rule"/> is null for a one-off item. <see cref="Holds"/> is "checklist", "project" or null; <see cref="Under"/> is the title of the project when this row is a project's next step on Today. <see cref="Time"/> is the optional time of day (null: some time on its day).
/// <see cref="DoneId"/> is the completion of today in the list All (what a tick there takes back), null when it is not done today or the read does not ask.
/// </summary>
public sealed record ItemRow(
    Guid Id, string Title, bool Household, string? AreaName, string? AreaIcon,
    Rule? Rule, DateOnly? StartsOn, DateOnly? DueOn, int? Minutes, string State, bool Paused, int Version,
    DateOnly? LastDoneOn, DateOnly? LastDueOn, Guid? AssigneeId = null, string? AssigneeName = null, bool Rotates = false,
    string? Holds = null, string? Under = null, TimeOnly? Time = null,
    int LinesTotal = 0, int LinesDone = 0, int StepNo = 0, int StepOf = 0, bool Google = false, int Priority = 2, Guid? DoneId = null)
{
    /// <summary>The kind in one word: "list" (a checklist), "project", "chore" (it comes back) or "task". What the item holds wins over its rule.</summary>
    public string Kind => Holds == "checklist" ? "list" : Holds == "project" ? "project" : Rule is not null ? "chore" : "task";
}

/// <summary>
/// A line of a checklist or a step of a project, as the item's page shows it (<see cref="State"/> open or done). A line's tick is its state alone; a step has its own completions, so
/// <see cref="CompletionId"/> is its newest one (to take it back), null for a line and for an open step.
/// </summary>
public sealed record LineRow(Guid Id, string Title, string State, int Version, Guid? CompletionId, int? Minutes = null, DateOnly? DoneOn = null);

/// <summary>An account that may be given an item or share one: active, with todo's role <c>admin</c> or <c>member</c> (both are adults).</summary>
public sealed record PersonRow(Guid Id, string Name);

/// <summary>One person of a rotating chore: their place in the fixed order, and how often they did that chore (its whole history).</summary>
public sealed record Seat(Guid User, string? Name, int Sort, int Times);

/// <summary>A person is away from <see cref="From"/> to <see cref="To"/>, both days included: every rotation skips them on those days.</summary>
public readonly record struct AwaySpan(Guid User, DateOnly From, DateOnly To);

/// <summary>An away span as the page lists it, with the person's name and its id (for removing it).</summary>
public sealed record AwayRow(Guid Id, Guid UserId, string UserName, DateOnly From, DateOnly To);

/// <summary>How often one person did an item: in the last 30 days and in the last 12 months (the 52 weeks of the squares). <see cref="UserId"/> is null for an account that is gone.</summary>
public sealed record PersonCount(Guid? UserId, string? Name, int Last30, int Year);

/// <summary>One completion as a page shows it: when, by whom (null when that account is gone), and how it was entered.</summary>
public sealed record CompletionRow(Guid Id, Guid ItemId, string ItemTitle, DateOnly DoneOn, DateTimeOffset DoneAt, DateOnly? DueOn, Guid? DoneBy, string? DoneByName, string Source, string? Holds = null, bool Repeats = false, bool IsStep = false, string? AreaName = null, string? AreaIcon = null);

/// <summary>What one day of the week strip says: the day, how many things are due on it, whether it is today and whether it is the day shown.</summary>
public readonly record struct PlanDay(DateOnly Day, int Due, bool IsToday, bool IsShown);

/// <summary>
/// A row of Today: an item due on the day shown (late when its due day was before today), or a completion of that day (done). <see cref="ForId"/> and <see cref="ForName"/> say whose turn it is
/// when the item is given to a person or rotates (null: everybody's).
/// </summary>
public sealed record TodayRow(ItemRow Item, DateOnly Due, int LateDays, CompletionRow? Done, Guid? ForId = null, string? ForName = null);

/// <summary>
/// Today: the person's today, the day shown, the seven days of its week, the rows of the day (late first, then due, then done) and, folded, the rows that are another person's turn
/// (<see cref="Others"/>; <see cref="OthersOpen"/> counts them all, <see cref="Rows"/> and the strip are the person's own and everybody's).
/// </summary>
public sealed record TodayView(DateOnly Today, DateOnly Day, PlanDay[] Strip, TodayRow[] Rows, int Open, bool Capped, TodayRow[] Others, int OthersOpen, int WeekDone = 0, int Ahead = 0, int Inbox = 0);

/// <summary>One square of the year: the week starting on <see cref="Monday"/>, and the tone of who did it most that week (0: not done, 1 to 3: a person of the legend).</summary>
public readonly record struct WeekSquare(DateOnly Monday, int Tone, int Times);

/// <summary>A person of the year's legend: the tone, the name (null: an account that is gone) and how often in the year; <see cref="Others"/>: everybody after the first tones together.</summary>
public sealed record LegendEntry(int Tone, string? Name, int Times, bool Others = false);

/// <summary>What calendar plans an item with (milestone 4): 1 first, 2 normal, 3 last; the smallest piece it may be cut into; whether it may be cut; the earliest day it may be planned.</summary>
public sealed record ItemPlanning(int Priority, int? MinPart, bool Splittable, DateOnly? NotBefore, bool NoReminder = false)
{
    public static readonly ItemPlanning Default = new(2, null, false, null);
}

/// <summary>One item with its numbers: the next due day, last done, the usual gap, the last 30 days, the year as 52 squares with its legend, and the newest completions.</summary>
public sealed record ItemView(
    ItemRow Item, string Note, Guid? AreaId, DateOnly Today, DateOnly? Due, int LateDays,
    CompletionRow? Last, double? UsualGap, int Last30, int Total, WeekSquare[] Weeks, LegendEntry[] Legend, CompletionRow[] History, bool Mine,
    PersonCount[] People, PersonRow[] Shared, Seat[] Rota, Seat? Next, Guid[] AwayToday, LineRow[] Lines, ItemPlanning? Planning = null, MonthSquare[]? Months = null, ItemLabel[]? Labels = null, Guid? Parent = null, SlotSpan? PlannedSlot = null);

/// <summary>The span calendar planned an item into for the reader (milestone: planned slot, docs/ARCHITECTURE.md section 9): never what is in the calendar, only when.</summary>
public sealed record SlotSpan(DateTimeOffset Start, DateTimeOffset End);

/// <summary>One of the last twelve months of an item's year: how often it was done in it and the first letters of who did it most (null: not done).</summary>
