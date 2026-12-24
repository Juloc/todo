using Todo.Logic;

namespace Todo.Data;

/// <summary>
/// A row of the four lists: an open item, or (<see cref="Done"/>) a completion of the day shown. <see cref="Due"/> is its next due day (null: none). <see cref="ForId"/> is the person it is for: the one it is given to,
/// whose turn it is, or the owner of a private item; null: nobody's, the household's. <see cref="AreaId"/> only when the reader may see the area.
/// </summary>
public sealed record BoardRow(ItemRow Item, DateOnly? Due, int LateDays, CompletionRow? Done, Guid? AreaId, Guid? ForId, string? ForName, DateTimeOffset Made = default)
{
    /// <summary>The order in a group: the day (none last), the time (a time first), the priority, then the order in which the items were made.</summary>
    public static int Compare(BoardRow a, BoardRow b)
    {
        var d = (a.Due ?? DateOnly.MaxValue).CompareTo(b.Due ?? DateOnly.MaxValue);
        if (d != 0) return d;
        if (a.Item.Time != b.Item.Time) return a.Item.Time is null ? 1 : b.Item.Time is null ? -1 : a.Item.Time.Value.CompareTo(b.Item.Time.Value);
        d = a.Item.Priority.CompareTo(b.Item.Priority);
        if (d != 0) return d;
        d = a.Made.CompareTo(b.Made);
        return d != 0 ? d : a.Item.Id.CompareTo(b.Item.Id);
    }
}

/// <summary>An area as the board's groups and filter know it.</summary>
public sealed record BoardArea(Guid Id, string Name, string Icon, bool Household);

/// <summary>
/// What the lists show: the person's today, the day shown, the rows (open ones in order, then what was done), whether rows were cut, the areas, people and labels the person may name, the labels and
/// calendar slots of the rows, and the numbers of the menu.
/// </summary>
public sealed record BoardView(DateOnly Today, DateOnly Day, BoardRow[] Rows, bool Capped, BoardArea[] Areas, PersonRow[] People, CaptureLabel[] Labels, ItemLabel[] RowLabels, Todo.Services.ItemSlot[] Slots, BoardCounts Counts);

/// <summary>The open rows each of the four lists shows without search and filters, of everything the reader sees: Eingang, Heute (late and today, not tomorrow), Demnächst and Alle.</summary>
public sealed record BoardCounts(int Inbox, int Today, int Next, int All);
