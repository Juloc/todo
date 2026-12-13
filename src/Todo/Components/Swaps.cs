namespace Todo.Components;

/// <summary>The names of the parts of the lists that a tick swaps in place (the base's post and swap, decision 731). A name a page does not carry is left alone, so one list serves the pages that share the rows.</summary>
internal static class Swaps
{
    /// <summary>Today, Eingang, Demnächst: the groups, the week and the numbers, the day line, the days of Demnächst.</summary>
    public static readonly string[] Days = ["today-groups", "today-side", "day-line", "up-days"];

    /// <summary>Alle: the line under the title and the table (its head, rows and foot).</summary>
    public static readonly string[] All = ["items-sum", "items-list"];
}
