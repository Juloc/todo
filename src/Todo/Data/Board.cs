using Todo.Logic;

namespace Todo.Data;

/// <summary>
/// A row of the four lists: an open item, or (<see cref="Done"/>) a completion of the day shown. <see cref="Due"/> is its next due day (null: none). <see cref="ForId"/> is the person it is for: the one it is given to,
/// whose turn it is, or the owner of a private item; null: nobody's, the household's. <see cref="AreaId"/> only when the reader may see the area.
/// </summary>
public sealed record BoardRow(ItemRow Item, DateOnly? Due, int LateDays, CompletionRow? Done, Guid? AreaId, Guid? ForId, string? ForName)
{
    /// <summary>The order in a group: the day (none last), the time (a time first), the priority, the title.</summary>
    public static int Compare(BoardRow a, BoardRow b)
    {
        var d = (a.Due ?? DateOnly.MaxValue).CompareTo(b.Due ?? DateOnly.MaxValue);
        if (d != 0) return d;
        if (a.Item.Time != b.Item.Time) return a.Item.Time is null ? 1 : b.Item.Time is null ? -1 : a.Item.Time.Value.CompareTo(b.Item.Time.Value);
        d = a.Item.Priority.CompareTo(b.Item.Priority);
        return d != 0 ? d : string.Compare(a.Item.Title, b.Item.Title, StringComparison.CurrentCultureIgnoreCase);
    }
}

/// <summary>An area as the board's groups and filter know it.</summary>
public sealed record BoardArea(Guid Id, string Name, string Icon, bool Household);

/// <summary>
/// What the lists show: the person's today, the day shown, the rows (open ones in order, then what was done), whether rows were cut, the areas, people and labels the person may name, the labels and
/// calendar slots of the rows, and the two numbers of the menu (Eingang, Heute).
/// </summary>
public sealed record BoardView(DateOnly Today, DateOnly Day, BoardRow[] Rows, bool Capped, BoardArea[] Areas, PersonRow[] People, CaptureLabel[] Labels, ItemLabel[] RowLabels, Todo.Services.ItemSlot[] Slots, int Inbox, int TodayOpen);
