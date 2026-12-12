namespace Todo.Logic;

/// <summary>What the head of All counts under a filter (F33): "2 of 21" instead of "21 items" over two rows.</summary>
public static class HeadCount
{
    /// <summary>True when a filter or a search narrows the list (then the head says "shown of all").</summary>
    public static bool Narrowed(bool area, bool label, bool kind, bool search) => area || label || kind || search;

    /// <summary>The rows shown; "50+" when the list goes on past this page.</summary>
    public static string Shown(int rows, bool more) => (more ? rows.ToString(System.Globalization.CultureInfo.InvariantCulture) + "+" : rows.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
