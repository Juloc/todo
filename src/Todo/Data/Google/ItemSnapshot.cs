using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Google;

/// <summary>An item as the sync sees it: its synced fields (a chore shows the next due day Todo derives and is never "done"), its row, and when it last changed.</summary>
internal sealed record ItemSnapshot(ItemRow Row, string Note, Guid? OwnerId, Guid? AreaId, Guid? ParentId, DateTimeOffset UpdatedAt, DateTimeOffset? DeletedAt)
{
    /// <summary>In the bin: not eligible for Google, like the trigger says (migration 013).</summary>
    public bool Binned => DeletedAt is not null;

    public bool IsChore => Row.Rule is not null;

    public DateOnly? Due => Row.Rule is { } r && Row.StartsOn is { } s ? Recurrence.Next(r, s, Row.LastDoneOn, Row.LastDueOn) : Row.DueOn;

    public SyncFields Fields => ItemFields.Of(Row.Title, Note, IsChore, Due, Row.State);

    public static async Task<ItemSnapshot?> LoadAsync(Q q, Guid id, CancellationToken ct, bool forUpdate = false)
    {
        if (forUpdate) await q.ExecAsync("select 1 from item where id = $1 for update", ct, id);
        return await q.FirstAsync($"select {ItemSql.Columns}, i.note, i.owner_id, i.area_id, i.parent_id, i.updated_at, i.deleted_at from item i {ItemSql.Joins} where i.id = $1",
            r => new ItemSnapshot(ItemSql.Read(r), r.GetString(ItemSql.Width), r.IsDBNull(ItemSql.Width + 1) ? null : r.GetGuid(ItemSql.Width + 1), r.IsDBNull(ItemSql.Width + 2) ? null : r.GetGuid(ItemSql.Width + 2), r.IsDBNull(ItemSql.Width + 3) ? null : r.GetGuid(ItemSql.Width + 3), r.GetFieldValue<DateTimeOffset>(ItemSql.Width + 4), r.IsDBNull(ItemSql.Width + 5) ? null : r.GetFieldValue<DateTimeOffset>(ItemSql.Width + 5)), ct, id);
    }
}
