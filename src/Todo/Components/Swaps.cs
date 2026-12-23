namespace Todo.Components;

/// <summary>The names of the parts of the lists that a tick swaps in place (the base's post and swap, decision 731). A name a page does not carry is left alone, so one list serves the pages that share the rows.</summary>
internal static class Swaps
{
    /// <summary>Today, Eingang, Demnächst: the groups, the week and the numbers, the day line, the days of Demnächst.</summary>
    public static readonly string[] Days = ["today-groups", "today-side", "day-line", "up-days"];

    /// <summary>Alle: the line under the title and the table (its head, rows and foot).</summary>
    public static readonly string[] All = ["items-sum", "items-list"];

    /// <summary>The item page after the item's Done or a step's tick: the facts that change (state, due, progress), the forms of Done and Delete, the steps or lines, the months and people, the history.</summary>
    public static readonly string[] Item = ["item-state", "item-due", "item-progress", "item-bar", "item-lines", "item-months", "item-people", "item-history"];

    /// <summary>The item page after a tick of a checklist line: no completion is made, so the history stays (an open fold is not closed).</summary>
    public static readonly string[] ItemLines = ["item-progress", "item-bar", "item-lines"];

    /// <summary>
    /// The parts a tick on the item page may swap, or null for a plain post that loads the page: the actions in the top bar (Done, Move) are outside the parts, so a tick that closes the item (the last open step or line, a one-off task)
    /// or opens it again needs the whole page, else the bar would keep a Done that does nothing.
    /// </summary>
    /// <param name="parts"><see cref="Item"/> or <see cref="ItemLines"/>.</param>
    /// <param name="itemOpen">Whether the item is open now.</param>
    /// <param name="closes">Whether this tick closes the item.</param>
    public static string[]? WhileOpen(string[] parts, bool itemOpen, bool closes) => itemOpen && !closes ? parts : null;
}
