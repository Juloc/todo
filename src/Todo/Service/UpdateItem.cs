using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// An item as the form can change it: what <c>update_item</c> reads before it changes anything and again after, so the tool's history keeps the values to go back to (<see cref="UndoUpdateItem"/>). The people are those of "who it is for": the one
/// person it is given to and the people who take turns.
/// </summary>
internal sealed record ItemSnap(
    string Title, string Note, bool Household, Guid? AreaId, string Comes, int? N, string? Unit, int Days, DateOnly? StartsOn, DateOnly? DueOn, int? Minutes, string? Holds,
    int Priority, int? MinPart, bool Splittable, DateOnly? NotBefore, bool NoReminder, TimeOnly? DueTime, int Version, Guid? Assignee, Guid[] Rotation)
{
    private const string Cut = "[removed]";        // what base puts where a value looked like a secret: it is no value to go back to

    /// <summary>The item the person sees (the one visibility condition, DATA-03), or null.</summary>
    public static async ValueTask<ItemSnap?> ReadAsync(SqlTx tx, Guid person, Guid item, CancellationToken ct)
    {
        var rows = await tx.QueryAsync($"""
            select i.title, i.note, i.owner_id is null, i.area_id, i.rule_kind, i.rule_n, i.rule_unit, i.rule_days, i.starts_on, i.due_on, i.minutes, i.holds, i.priority, i.min_part_minutes, i.splittable, i.not_before,
                   i.no_reminder, i.due_time, i.version, i.assignee_id, coalesce((select array_agg(r.user_id order by r.sort) from item_rotation r where r.item_id = i.id), array[]::uuid[])
            from item i where {Visible.Item} and i.parent_id is null and i.id = $2
            """, r => new ItemSnap(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? "once" : r.GetString(4), r.IsDBNull(5) ? null : r.GetInt16(5), r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? 0 : r.GetInt16(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8), r.IsDBNull(9) ? null : r.GetFieldValue<DateOnly>(9), r.IsDBNull(10) ? null : r.GetInt16(10), r.IsDBNull(11) ? null : r.GetString(11),
                r.GetInt16(12), r.IsDBNull(13) ? null : r.GetInt16(13), r.GetBoolean(14), r.IsDBNull(15) ? null : r.GetFieldValue<DateOnly>(15), r.GetBoolean(16), r.IsDBNull(17) ? null : r.GetFieldValue<TimeOnly>(17),
                r.GetInt32(18), r.IsDBNull(19) ? null : r.GetGuid(19), r.GetFieldValue<Guid[]>(20)), ct, person, item);
        return rows.Count == 0 ? null : rows[0];
    }

    public JsonNode ToJson() => JsonSerializer.SerializeToNode(this)!;

    public static ItemSnap? FromJson(string? json)
    {
        try { return json is null ? null : JsonSerializer.Deserialize<ItemSnap>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>The item as the form would send it, to save it with <paramref name="version"/>. <paramref name="current"/> stands in for a title or note that base had cut out of the history (it looked like a secret).</summary>
    public ItemInput ToInput(Guid id, int version, ItemSnap current) => new(id, version, Title == Cut ? current.Title : Title, Note == Cut ? current.Note : Note, Household, AreaId, Comes, N, Unit, Days, StartsOn, DueOn, Minutes,
        Assignee is null && Rotation.Length == 0 ? new ItemWho(null, null, []) : new ItemWho(null, Assignee, Rotation), Holds: Holds, Priority: Priority, MinPart: MinPart, Splittable: Splittable, NotBefore: NotBefore, NoReminder: NoReminder, DueTime: DueTime);
}

/// <summary>
/// What an AI changes of an item: only what it names changes, the rest stays as the item has it (title, note, when, rule, area, priority, size, the person it is for). <see cref="Version"/> is the one read last (a change meanwhile is 409).
/// <see cref="Comes"/> is "once", "after", "every" or "weekdays"; naming it takes its <see cref="N"/>, <see cref="Unit"/> or <see cref="Days"/> too. <see cref="PersonId"/> gives the item to that person.
/// </summary>
public sealed record UpdateItemInput(
    Guid Id, int Version, string? Title = null, string? Note = null, Guid? AreaId = null, DateOnly? DueOn = null, TimeOnly? Time = null, string? Comes = null, int? N = null, string? Unit = null, int? Days = null,
    DateOnly? StartsOn = null, int? Minutes = null, int? Priority = null, Guid? PersonId = null);

/// <summary>
/// Changes an item through the form's one save (<see cref="Items.SaveAsync{T}"/>, the same checks and the same visibility and version rules): another person's private item is 404, an old version 409, and a person an item is only shared with keeps
/// whose it is and its area. The tool's history keeps the item before and after, so the person can undo it (<see cref="UndoUpdateItem"/>).
/// </summary>
[Tool(Main = true)]
public sealed class UpdateItem(Zones zones, TimeProvider time) : ToolWrite<UpdateItemInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { Undo = typeof(UndoUpdateItem), GoesOut = false };

    protected override ValueTask<Result<Guid>> Write(Call<UpdateItemInput> c) => ChangeAsync(c, c.In, zones, time);

    /// <summary>The one change of an item by a tool, also for <see cref="Todo.Google.WriteGoogleItem"/>.</summary>
    internal static async ValueTask<Result<Guid>> ChangeAsync<T>(Call<T> c, UpdateItemInput i, Zones zones, TimeProvider time)
    {
        var was = await ItemSnap.ReadAsync(c.Tx, c.UserId, i.Id, c.Ct);
        if (was is null) return Error.NotFound();
        if (was.Version != i.Version) return Error.Conflict("item.changed", "The item changed meanwhile.");
        if (i.AreaId is not null)
        {
            // a person an item is only shared with does not file it (the form's rule): say so, never drop the change silently
            var owner = await c.Tx.QueryAsync($"select i.owner_id from item i where {Visible.Item} and i.id = $2", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), c.Ct, c.UserId, i.Id);
            if (owner.Count > 0 && owner[0] is { } o && o != c.UserId) return Error.Forbidden("item.owner_only", "Only the owner changes the area of a private item.");
        }
        var comes = i.Comes ?? was.Comes;
        var input = new ItemInput(i.Id, i.Version, i.Title ?? was.Title, i.Note ?? was.Note, was.Household, i.AreaId ?? was.AreaId, comes, i.N ?? was.N, i.Unit ?? was.Unit, i.Days ?? was.Days,
            i.StartsOn ?? was.StartsOn, i.DueOn ?? was.DueOn, i.Minutes ?? was.Minutes, i.PersonId is { } who ? new ItemWho(null, who, []) : null, Holds: was.Holds, Priority: i.Priority ?? was.Priority,
            MinPart: was.MinPart, Splittable: was.Splittable, NotBefore: was.NotBefore, NoReminder: was.NoReminder, DueTime: i.Time ?? was.DueTime);
        if (input.Check() is { } wrong) return wrong;
        var saved = await Items.SaveAsync(c, input, zones, time);
        if (!saved.Ok) return saved;
        if (c.Recording) c.Changed("update", "item", i.Id.ToString("D"), was.ToJson(), (await ItemSnap.ReadAsync(c.Tx, c.UserId, i.Id, c.Ct))?.ToJson());
        return saved;
    }
}

/// <summary>
/// The Undo of <see cref="UpdateItem"/>, run by the person on "what my AI did": saves the values the tool's history kept before the call, if the item still stands as the call left it (its version is the one after the call, else 409), through the same
/// save. It works only for a call whose Undo the person pressed (base marks the change as undone inside this transaction), so called by itself it does nothing.
/// </summary>
[Tool]
public sealed class UndoUpdateItem(Zones zones, TimeProvider time) : ToolWrite<Guid, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<Guid>> Write(Call<Guid> c)
    {
        var kept = await c.Tx.QueryAsync("""
            select before_json::text, after_json::text from ai_changes
            where user_id = $1 and tool = 'update_item' and entity = 'item' and entity_id = $2 and undone_at is not null and xmin = pg_current_xact_id()::xid
            order by id desc limit 1
            """, r => (Before: ItemSnap.FromJson(r.GetString(0)), After: ItemSnap.FromJson(r.GetString(1))), c.Ct, c.UserId, c.In.ToString("D"));
        if (kept.Count == 0 || kept[0].Before is not { } before || kept[0].After is not { } after) return Error.NotFound();
        var now = await ItemSnap.ReadAsync(c.Tx, c.UserId, c.In, c.Ct);
        if (now is null) return Error.NotFound();
        if (now.Version != after.Version) return Error.Conflict("item.changed", "The item changed after the AI changed it, so it is not put back.");
        return await Items.SaveAsync(c, before.ToInput(c.In, now.Version, now), zones, time);
    }
}
