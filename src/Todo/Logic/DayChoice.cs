namespace Todo.Logic;

/// <summary>The day buttons of the item form (Heute, Morgen, Wochenende, Nächste Woche, Datum): what each one means from the person's today. Pure.</summary>
public static class DayChoice
{
    public static readonly string[] Names = ["today", "tomorrow", "weekend", "nextweek", "date"];

    /// <summary>
    /// The day a button chose: today; tomorrow; the weekend (the coming Saturday, or today on a Saturday or Sunday); next week (the Monday after today). "date" and anything else is no day of its own (null): the date field decides.
    /// </summary>
    public static DateOnly? Resolve(string? choice, DateOnly today) => choice switch
    {
        "today" => today,
        "tomorrow" => today.AddDays(1),
        "weekend" => today.DayOfWeek switch { DayOfWeek.Saturday or DayOfWeek.Sunday => today, _ => today.AddDays((int)DayOfWeek.Saturday - (int)today.DayOfWeek) },
        "nextweek" => NextMonday(today),
        _ => null,
    };

    private static DateOnly NextMonday(DateOnly today)
    {
        var ahead = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(ahead == 0 ? 7 : ahead);
    }

    /// <summary>Which button an existing day is: today, tomorrow or "date" (the field holds it); no day: none.</summary>
    public static string Of(DateOnly? day, DateOnly today) => day is not { } d ? "" : d == today ? "today" : d == today.AddDays(1) ? "tomorrow" : "date";
}
