using Todo.Logic;

namespace Todo.Data;

/// <summary>
/// A row of the one list: an open item, or (<see cref="Done"/>) a completion of today. <see cref="Due"/> is its next due day (null: none). <see cref="ForId"/> is the person it is for: the one it is given to,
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
public sealed record BoardArea(Guid Id, string Name, string Icon, bool Household, int? Color = null, bool Resting = false);

/// <summary>
/// What the list shows: the person's today, the rows (open ones in order, then what was done), whether rows were cut, the areas, people and labels the person may name, the labels and
/// calendar slots of the rows, and the numbers of the menu.
/// </summary>
public sealed record BoardView(DateOnly Today, BoardRow[] Rows, bool Capped, BoardArea[] Areas, PersonRow[] People, CaptureLabel[] Labels, ItemLabel[] RowLabels, Todo.Services.ItemSlot[] Slots, BoardCounts Counts);

/// <summary>The inbox (no day, no area) and what is due up to today (the menu's number), of everything the reader sees.</summary>
public sealed record BoardCounts(int Inbox, int Today);
