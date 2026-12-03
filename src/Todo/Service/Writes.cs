using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// An item as the form sends it. <see cref="Id"/> null makes a new one; <see cref="Comes"/> is "after", "every", "weekdays" or "once". The input checks itself (FORM-02): every
/// wrong field is named at once, before anything is asked of the database.
/// </summary>
public sealed record ItemInput(
    Guid? Id, int Version, string Title, string Note, bool Household, Guid? AreaId,
    string Comes, int? N, string? Unit, int Days, DateOnly? StartsOn, DateOnly? DueOn, int? Minutes)
{
    public static readonly string[] Kinds = ["after", "every", "weekdays", "once"];

    public Error? Check()
    {
        var v = new Validator();
        v.Text("title", Title, 200);
        v.OptionalText("note", Note, 2000, multiline: true);
        var comes = v.OneOf("comes", Comes, Kinds);
        if (comes != "once")
        {
            v.Int("n", N, 1, 365);
            if (comes != "weekdays") v.OneOf("unit", Unit, Rule.Units);
            else if (Days is < 1 or > 127) v.Fail("days", Validator.Required);
        }
        if (Minutes is { } m && (m < 1 || m > 600)) v.Fail("minutes", Validator.OutOfRange);
        return v.Error;
    }

    public Rule? Rule => Comes == "once" ? null : new Rule(Comes, N ?? 1, Comes == "weekdays" ? "week" : Unit ?? "day", Comes == "weekdays" ? Days : 0);
}

/// <summary>
/// Makes or changes an item (one call, one transaction). The area must be visible to the writer, and a household item only sits in a household area (a private area's name must
/// not show to everyone). A change finds the item through the visibility condition and its version: another person's private item and a page that is out of date both change
/// nothing (404, 409). Any adult may make a household item private (it is then theirs); only its owner makes a private item the household's (owner, 2026-12-01).
/// </summary>
[NoTool("the page's form with a version for changes; a tool makes an item with add_item")]
public sealed class SaveItem(Zones zones, TimeProvider time) : Service<ItemInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(ItemInput input) => input.Check();

    protected override async ValueTask<Result<Guid>> Run(Call<ItemInput> c)
    {
        var i = c.In;
        if (i.Id is null) return await Items.CreateAsync(c, i, zones, time);
        if (await Items.AreaProblemAsync(c, i) is { } problem) return problem;
        var rule = i.Rule;
        object? owner = i.Household ? null : c.UserId;
        var title = i.Title.Trim();
        var note = (i.Note ?? "").Trim();
        var id = i.Id.Value;
        // private to the household only by its owner: a private item that is visible is the caller's own in milestone 1; the check stays for the shares of milestone 2
        var changed = await c.Tx.ExecAsync($"""
            update item i set owner_id = $3, area_id = $4, title = $5, note = $6, rule_kind = $7, rule_n = $8, rule_unit = $9, rule_days = $10, starts_on = $11, due_on = $12,
                   minutes = $13, version = i.version + 1, updated_at = now()
            where {Visible.Item} and i.id = $2 and i.version = $14 and ($3::uuid is not null or i.owner_id is null or i.owner_id = $1)
            """, c.Ct, c.UserId, id, owner, i.AreaId, title, note, rule?.Kind, (short?)rule?.N, rule?.Unit, (short?)rule?.Days,
            rule is null ? null : i.StartsOn ?? Days.Today(zones, c.Caller, time), rule is null ? i.DueOn : null, (short?)i.Minutes, i.Version);
        if (changed == 1) return id;
        return await Items.ExistsAsync(c.Tx, c.UserId, id, c.Ct) ? Error.Conflict("item.changed", "The item changed meanwhile.") : Error.NotFound();
    }
}


/// <summary>
/// What an AI (or any caller through the tool door) gives to make an item: only the title is needed, every other member has a default a model can leave out.
/// A new item is private to the person unless <see cref="Household"/> says otherwise (the cautious default for something an agent makes).
/// </summary>
public sealed record AddItemInput(
    string Title, string Note = "", bool Household = false, Guid? AreaId = null, DateOnly? DueOn = null,
    string Comes = "once", int? N = null, string? Unit = null, int Days = 0, DateOnly? StartsOn = null, int? Minutes = null)
{
    public ItemInput ToItem() => new(null, 0, Title, Note, Household, AreaId, Comes, N, Unit, Days, StartsOn, DueOn, Minutes);
}

/// <summary>Makes a new item from the short input of <see cref="AddItemInput"/>: the same checks and the same insert as the form (<see cref="Items.CreateAsync{T}"/>). Never changes an existing item.</summary>
[Tool(Main = true)]
public sealed class AddItem(Zones zones, TimeProvider time) : Service<AddItemInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(AddItemInput input) => input.ToItem().Check();

    protected override async ValueTask<Result<Guid>> Run(Call<AddItemInput> c) => await Items.CreateAsync(c, c.In.ToItem(), zones, time);
}

public sealed record ItemVersion(Guid Id, int Version);

/// <summary>Deletes an item with its history (asked first with how many completions go with it). Only the version the page showed: a tick on another device meanwhile is 409.</summary>
[NoTool("an agent never deletes an item with its history; the person does that on the page")]
public sealed class DeleteItem : Service<ItemVersion, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<None>> Run(Call<ItemVersion> c)
    {
        var gone = await c.Tx.ExecAsync($"delete from item i where {Visible.Item} and i.id = $2 and i.version = $3", c.Ct, c.UserId, c.In.Id, c.In.Version);
        if (gone == 1) return new None();
        return await Items.ExistsAsync(c.Tx, c.UserId, c.In.Id, c.Ct) ? Error.Conflict("item.changed", "The item changed meanwhile.") : Error.NotFound();
    }
}

/// <param name="CompletionId">Made by the page (UUID v7): the same post twice makes one completion.</param>
/// <param name="On">An earlier day (done earlier), or null for today.</param>
public sealed record CompleteInput(Guid ItemId, Guid CompletionId, DateOnly? On);

/// <summary>
/// Ticks an item off today, or enters it for an earlier day (at most 365 back). <c>insert … on conflict (id) do nothing</c>, then the row of that id must be of this item and this
/// person, else <c>invalid</c>: a re-used or guessed id never says "done" for nothing and never touches another row. The item is found through the visibility condition and locked.
/// </summary>
[Tool(Main = true)]
public sealed class Complete(Zones zones, TimeProvider time) : Service<CompleteInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<Guid>> Run(Call<CompleteInput> c)
    {
        var zone = zones.For(c.Caller);
        var now = time.GetUtcNow();
        var today = Days.Today(zones, c.Caller, time);
        if (c.In.On is { } on && (on > today || on.DayNumber < today.DayNumber - 365))
            return new Error(ErrorKind.Invalid, "invalid", "The day is in the future or more than a year back.", new Dictionary<string, string> { ["on"] = Validator.OutOfRange });
        var later = c.In.On is { } past && past != today;
        var doneOn = c.In.On ?? today;
        var item = await Items.LockAsync(c.Tx, c.UserId, c.In.ItemId, doneOn, later, c.Ct);
        if (item is null) return Error.NotFound();
        var (row, before) = item.Value;
        // the due day it settles: for a tick the day it is due now; for a day before, the day it was due as the history stood before that day; nothing before the first day
        DateOnly? settles = row.Rule is { } r && row.StartsOn is { } s
            ? (later ? (doneOn < s ? null : Recurrence.Next(r, s, before.Done, before.Due)) : Recurrence.Next(r, s, row.LastDoneOn, row.LastDueOn))
            : row.DueOn;
        await c.Tx.ExecAsync("""
            insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source) values ($1, $2, $3, $4, $5, $6, $7, $8) on conflict (id) do nothing
            """, c.Ct, c.In.CompletionId, c.In.ItemId, c.UserId, doneOn, later ? Days.NoonOf(doneOn, zone) : now, now, settles, later ? "later" : "tap");
        var mine = await c.Tx.QueryAsync("select item_id = $2 and done_by = $3 from completion where id = $1", r2 => r2.GetBoolean(0), c.Ct, c.In.CompletionId, c.In.ItemId, c.UserId);
        if (mine.Count == 0 || !mine[0]) return Error.Invalid("invalid", "That completion id belongs to something else.");
        await c.Tx.ExecAsync("update item set version = version + 1, state = case when rule_kind is null then 'done' else state end, updated_at = now() where id = $1", c.Ct, c.In.ItemId);
        return c.In.CompletionId;
    }
}

/// <summary>Removes one completion of a visible item into the trash, where it waits ten minutes for its undo (scope rule 2: never silently). A one-off item opens again.</summary>
[NoTool("removing a completion is the person's act on the page, with its undo")]
public sealed class RemoveCompletion : Service<Guid, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<Guid>> Run(Call<Guid> c)
    {
        await c.Tx.ExecAsync("delete from completion_trash where removed_at < now() - interval '10 minutes'", c.Ct);
        var moved = await c.Tx.QueryAsync($"""
            with gone as (delete from completion k using item i where i.id = k.item_id and {Visible.Item} and k.id = $2 returning k.*)
            insert into completion_trash (id, item_id, done_by, done_on, done_at, entered_at, due_on, source, removed_by)
            select id, item_id, done_by, done_on, done_at, entered_at, due_on, source, $1 from gone returning item_id
            """, r => r.GetGuid(0), c.Ct, c.UserId, c.In);
        if (moved.Count == 0) return Error.NotFound();
        await Items.HistoryChangedAsync(c.Tx, moved[0], c.Ct);
        return moved[0];
    }
}

/// <summary>Puts a removed completion back exactly as it was: only for the person who removed it, only within ten minutes, only on an item they still see.</summary>
[NoTool("the undo of a removal belongs to the page")]
public sealed class RestoreCompletion : Service<Guid, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<Guid>> Run(Call<Guid> c)
    {
        var back = await c.Tx.QueryAsync($"""
            with back as (
                delete from completion_trash t using item i
                where i.id = t.item_id and {Visible.Item} and t.id = $2 and t.removed_by = $1 and t.removed_at >= now() - interval '10 minutes' returning t.*)
            insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
            select id, item_id, done_by, done_on, done_at, entered_at, due_on, source from back on conflict (id) do nothing returning item_id
            """, r => r.GetGuid(0), c.Ct, c.UserId, c.In);
        if (back.Count == 0) return Error.NotFound();
        await Items.HistoryChangedAsync(c.Tx, back[0], c.Ct);
        return back[0];
    }
}

public sealed record AreaInput(Guid? Id, string Name, string Icon, bool Household);

/// <summary>Makes or renames an area: the household's (any person) or the person's own. A name is unique per owner without regard to case.</summary>
[NoTool("areas are set up by the people on the page")]
public sealed class SaveArea : Service<AreaInput, Guid>
{
    public static readonly string[] Icons = ["home", "drop", "flame", "coffee", "paw", "child", "car", "heart", "pill", "cart", "bag", "gift", "plug", "sun", "folder", "file", "receipt", "list"];

    public override ServiceInfo Info => new(Op.Write, "areas.write");

    protected override Error? Validate(AreaInput input)
    {
        var v = new Validator();
        v.Text("name", input.Name, 60);
        v.OneOf("icon", input.Icon, Icons);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<AreaInput> c)
    {
        object? owner = c.In.Household ? null : c.UserId;
        var name = c.In.Name.Trim();
        var taken = await c.Tx.QueryAsync("""
            select 1 from area where coalesce(owner_id, '00000000-0000-0000-0000-000000000000') = coalesce($1::uuid, '00000000-0000-0000-0000-000000000000') and lower(name) = lower($2) and id <> coalesce($3, '00000000-0000-0000-0000-000000000000')
            """, r => r.GetInt32(0), c.Ct, owner, name, c.In.Id);
        if (taken.Count > 0) return new Error(ErrorKind.Invalid, "invalid", "That name is taken.", new Dictionary<string, string> { ["name"] = "taken" });
        if (c.In.Id is not { } id)
        {
            var made = Ids.New();
            await c.Tx.ExecAsync("insert into area (id, owner_id, name, icon) values ($1, $2, $3, $4)", c.Ct, made, owner, name, c.In.Icon);
            return made;
        }
        var changed = await c.Tx.ExecAsync($"update area a set name = $3, icon = $4 where {Visible.Area} and a.id = $2", c.Ct, c.UserId, id, name, c.In.Icon);
        return changed == 1 ? id : Error.NotFound();
    }
}

/// <summary>Deletes an area (the household's, or one's own); its items stay, without an area.</summary>
[NoTool("an agent never deletes an area")]
public sealed class DeleteArea : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "areas.write");

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await c.Tx.ExecAsync($"delete from area a where {Visible.Area} and a.id = $2", c.Ct, c.UserId, c.In) == 1 ? new None() : Error.NotFound();
}

/// <summary>The write rules of items that are more than one statement (SVC-01: logic takes the transaction).</summary>
internal static class Items
{
    /// <summary>The area must be one the writer sees, and a household item only sits in a household area (a private area's name must not show to everyone).</summary>
    public static async ValueTask<Error?> AreaProblemAsync<T>(Call<T> c, ItemInput i)
    {
        if (i.AreaId is not { } area) return null;
        var ok = await c.Tx.QueryAsync($"select a.owner_id is null from area a where {Visible.Area} and a.id = $2", r => r.GetBoolean(0), c.Ct, c.UserId, area);
        return ok.Count == 0 || (i.Household && !ok[0]) ? new Error(ErrorKind.Invalid, "invalid", "The area is not one this item may use.", new Dictionary<string, string> { ["area"] = "invalid" }) : null;
    }

    /// <summary>Makes a new item (the one place that does; the page's form and the AI's tool both come here).</summary>
    public static async ValueTask<Result<Guid>> CreateAsync<T>(Call<T> c, ItemInput i, Zones zones, TimeProvider time)
    {
        if (await AreaProblemAsync(c, i) is { } problem) return problem;
        var rule = i.Rule;
        var made = Ids.New();
        await c.Tx.ExecAsync("""
            insert into item (id, owner_id, area_id, title, note, rule_kind, rule_n, rule_unit, rule_days, starts_on, due_on, minutes, created_by)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)
            """, c.Ct, made, i.Household ? null : c.UserId, i.AreaId, i.Title.Trim(), (i.Note ?? "").Trim(), rule?.Kind, (short?)rule?.N, rule?.Unit, (short?)rule?.Days,
            rule is null ? null : i.StartsOn ?? Days.Today(zones, c.Caller, time), rule is null ? i.DueOn : null, (short?)i.Minutes, c.UserId);
        return made;
    }

    public static async ValueTask<bool> ExistsAsync(SqlTx tx, Guid me, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select 1 from item i where {Visible.Item} and i.id = $2", r => r.GetInt32(0), ct, me, id)).Count > 0;

    /// <summary>
    /// Locks a visible item and reads it with its history; for an entry afterwards also the newest day done and settled BEFORE that day (what the item stood at then).
    /// Null: not found (or another person's private item).
    /// </summary>
    public static async ValueTask<(ItemRow Row, (DateOnly? Done, DateOnly? Due) Before)?> LockAsync(SqlTx tx, Guid me, Guid id, DateOnly day, bool later, CancellationToken ct)
    {
        var locked = await tx.QueryAsync($"select 1 from item i where {Visible.Item} and i.id = $2 for update", r => r.GetInt32(0), ct, me, id);
        if (locked.Count == 0) return null;
        var rows = await tx.QueryAsync($"select {ItemSql.Columns} from item i {ItemSql.Joins} where i.id = $1", ItemSql.Read, ct, id);
        (DateOnly? Done, DateOnly? Due) before = (null, null);
        if (later)
        {
            var b = await tx.QueryAsync("select max(done_on), max(due_on) from completion where item_id = $1 and done_on < $2",
                r => (r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(1)), ct, id, day);
            before = b[0];
        }
        return (rows[0], before);
    }

    /// <summary>After a removal or a restore: the version grows, and a one-off item is done exactly while it has a completion.</summary>
    public static async ValueTask HistoryChangedAsync(SqlTx tx, Guid item, CancellationToken ct) =>
        await tx.ExecAsync("""
            update item set version = version + 1, updated_at = now(),
                   state = case when rule_kind is not null then state when exists (select 1 from completion where item_id = $1) then 'done' else 'open' end
            where id = $1
            """, ct, item);
}
