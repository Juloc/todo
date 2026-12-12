namespace Todo.Logic;

/// <summary>The folded "Verlauf" line of an item (F32): the last day only together with a count that matches it; no completions is "never", never "date · 0 times".</summary>
public static class HistoryLine
{
    /// <summary>The day to show next to the count, or null when the line says "never" (nothing was done, or the count is 0).</summary>
    public static DateOnly? Of(DateOnly? last, int total) => last is { } d && total > 0 ? d : null;
}
