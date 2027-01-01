using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// Who an item is for, as the form's "Who" part sends it, saved with the item in one transaction. <see cref="Share"/> is everybody a private item is shared with (null: not asked, leave it; ignored for
/// a household item and for a person the item is only shared with); <see cref="Assignee"/> the one person it is given to; <see cref="Rotation"/> the people who take turns, in their order (not together
/// with an assignee, at least two, a chore only).
/// </summary>
public sealed record ItemWho(Guid[]? Share, Guid? Assignee, Guid[] Rotation);

/// <summary>
/// An item as the form sends it. <see cref="Id"/> null makes a new one; <see cref="Comes"/> is "after", "every", "weekdays" or "once". The input checks itself (FORM-02): every
/// wrong field is named at once, before anything is asked of the database. <see cref="ForWhom"/> null leaves who it is for as it is (a tool's new item is nobody's in particular). <see cref="Holds"/> is "checklist" (lines without order or dates), "project" (ordered steps, a task) or null; an item that still has lines cannot stop holding. <see cref="KeepWhose"/> (a change only): the form did not ask whose it is or in which area, so both stay as they are (a person a private item is shared with gets no such fields).
/// What calendar plans with (milestone 4): <see cref="Priority"/> 1 (first), 2 (normal) or 3 (last), <see cref="MinPart"/> the smallest piece in minutes it may be cut into (not more than the size), <see cref="Splittable"/> whether it may be cut at all,
/// <see cref="NotBefore"/> the earliest day it may be planned (not after its due day).
/// </summary>
public sealed record ItemInput(
    Guid? Id, int Version, string Title, string Note, bool Household, Guid? AreaId,
    string Comes, int? N, string? Unit, int Days, DateOnly? StartsOn, DateOnly? DueOn, int? Minutes, ItemWho? ForWhom = null, bool KeepWhose = false, string? Holds = null,
    int Priority = 2, int? MinPart = null, bool Splittable = false, DateOnly? NotBefore = null, bool NoReminder = false, TimeOnly? DueTime = null, string[]? NewLines = null)
{
    public static readonly string[] HoldKinds = ["checklist", "project"];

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
        if (Priority is < 1 or > 3) v.Fail("priority", Validator.OutOfRange);
        if (MinPart is { } part && (part < 1 || part > 600 || (Minutes is { } size && part > size) || Minutes is null)) v.Fail("min_part", Validator.OutOfRange);
        if (NotBefore is { } early && comes == "once" && DueOn is { } late && early > late) v.Fail("not_before", Validator.OutOfRange);
        if (NewLines is { Length: > 0 } lines && (Holds is null || lines.Length > ReadItem.LineCap || lines.Any(l => l.Length > 200))) v.Fail(Holds == "project" ? "steps" : "lines", Validator.OutOfRange);
        if (Holds is not null && Array.IndexOf(HoldKinds, Holds) < 0) v.Fail("holds", Validator.NotValid);
        else if (Holds == "project" && comes != "once") v.Fail("holds", Validator.NotValid);          // a project is done once; a chore holds a checklist at most
        if (ForWhom is { } who)
        {
            if (who.Share is { Length: > SaveSharing.Max }) v.Fail("share", Validator.OutOfRange);
            if (who.Rotation is null || who.Rotation.Length > SaveSharing.Max) v.Fail("rota", Validator.OutOfRange);
            else if (Todo.Logic.Who.Check(who.Assignee, who.Rotation, comes != "once") is { Fields: { } shape }) foreach (var (field, code) in shape) v.Fail(field, code);
        }
        return v.Error;
    }

    public Rule? Rule => Comes == "once" ? null : new Rule(Comes, N ?? 1, Comes == "weekdays" ? "week" : Unit ?? "day", Comes == "weekdays" || (Comes == "every" && Unit == "month") ? Days : 0);
}

/// <summary>
/// Makes or changes an item (one call, one transaction). The area must be visible to the writer, and a household item only sits in a household area (a private area's name must
/// not show to everyone). A change finds the item through the visibility condition and its version: another person's private item and a page that is out of date both change
/// nothing (404, 409). Any adult may make a household item private (it is then theirs, and its assignment is cleared); only its owner makes a private item the household's (its shares
/// then go: everyone sees it). The "Who" part of the form (<see cref="ItemInput.ForWhom"/>) is saved in the same transaction: its sharing, then who it is given to, so a post never saves
/// an item and then fails to give it. A chore is never done: an item that was a done task and is made a chore opens again (docs/DECISIONS.md, 2026-12-13). A person a private item is shared with edits its fields but is none of that: they cannot make it the household's (403), take it over, or move it into
/// an area of theirs (owner, 2026-12-04).
/// </summary>
[NoTool("the page's form; a tool adds an item with add_item and changes one with update_item")]
public sealed class SaveItem(Zones zones, TimeProvider time) : Service<ItemInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(ItemInput input) => input.Check();

    protected override async ValueTask<Result<Guid>> Run(Call<ItemInput> c) => await Items.SaveAsync(c, c.In, zones, time);
}


/// <summary>
/// What an AI (or any caller through the tool door) gives to make an item: only the title is needed, every other member has a default a model can leave out.
/// A new item is private to the person unless <see cref="Household"/> says otherwise (the cautious default for something an agent makes).
/// </summary>
public sealed record AddItemInput(
    string Title, string Note = "", bool Household = false, Guid? AreaId = null, DateOnly? DueOn = null,
    string Comes = "once", int? N = null, string? Unit = null, int Days = 0, DateOnly? StartsOn = null, int? Minutes = null,
    Guid[]? Labels = null, int? Priority = null, TimeOnly? Time = null, Guid? PersonId = null)
{
    /// <summary>The item as the form would send it: the same <see cref="ItemInput.Check"/>, the same insert; <see cref="PersonId"/> is who it is for (the form's "Who" part: given to that one person).</summary>
    public ItemInput ToItem() => new(null, 0, Title, Note, Household, AreaId, Comes, N, Unit, Days, StartsOn, DueOn, Minutes,
        PersonId is { } who ? new ItemWho(null, who, []) : null, Priority: Priority ?? 2, DueTime: Time);
}

/// <summary>Makes a new item from the short input of <see cref="AddItemInput"/>: the same checks and the same insert as the form (<see cref="Items.CreateAsync{T}"/>). Never changes an existing item.</summary>
[Tool(Main = true)]
public sealed class AddItem(Zones zones, TimeProvider time) : ToolWrite<AddItemInput, Guid>
{
    // the undo is its own tool (not DeleteItem): base's undo takes the one id the call is recorded with, and DeleteItem asks for the version too
    public override ServiceInfo Info => new(Op.Write, "items.write") { Undo = typeof(UndoAddItem), GoesOut = false };

    protected override Error? Validate(AddItemInput input) => input.ToItem().Check();

    protected override async ValueTask<Result<Guid>> Write(Call<AddItemInput> c)
    {
        var made = await Items.CreateAsync(c, c.In.ToItem(), zones, time);
        if (made.Ok && c.In.Labels is { Length: > 0 } labels && await Labels.SetAsync(c.Tx, c.UserId, made.Value, labels, c.Ct) is { } problem) return problem;          // the form's rule for labels; an error rolls the new item back
        if (made.Ok) await Items.RecordedAsync(c, made.Value, c.In.Title);
        return made;
    }
}

/// <summary>
/// The Undo of <see cref="AddItem"/> and <see cref="CaptureItem"/>, run by the person on "what my AI did" (never by the AI itself): moves the item the call made to the bin (30 days). It works only for an item that a recorded call of the AI
/// made and that the person pressed Undo for (base marks the change as undone inside this very transaction), so called by itself it does nothing but answer "not found".
/// </summary>
[Tool]
public sealed class UndoAddItem(TimeProvider time) : ToolWrite<Guid, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<Guid>> Write(Call<Guid> c)
    {
        if (await Items.ClaimedAsync(c.Tx, c.UserId, ["add_item", "capture_item"], c.In, c.Ct) is not { } left) return Error.NotFound();
        var now = await c.Tx.QueryAsync($"select i.version from item i where {Visible.Item} and i.id = $2", r => r.GetInt32(0), c.Ct, c.UserId, c.In);
        if (now.Count == 0) return Error.NotFound();
        if (now[0] != left) return Error.Conflict("item.changed", "The item changed after the AI made it, so it is not taken back.");
        return await Items.BinAsync(c.Tx, c.UserId, [c.In], null, Items.Moment(time), c.Ct) == 1 ? c.In : Error.NotFound();
    }
}

public sealed record ItemVersion(Guid Id, int Version);

/// <summary>Moves an item to the bin (no question, Undo for 30 days, base's <see cref="Bin"/> on the owner key). Only the version the page showed: a tick on another device meanwhile is 409. A household item any adult may delete; a private item only its owner (403 for a person it is shared with).</summary>
[Tool(Main = true)]
public sealed class DeleteItem(TimeProvider time) : ToolWrite<ItemVersion, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Write(Call<ItemVersion> c)
    {
        // into the bin, not away (decision 484): it stays 30 days and the page's toast offers Undo
        var gone = await Items.BinAsync(c.Tx, c.UserId, [c.In.Id], c.In.Version, Items.Moment(time), c.Ct);
        if (gone == 1) return new None();
        // not deleted: not found, or a private item that is only shared with the person (only its owner deletes it), or an older version
        var found = await Family.LockAsync(c.Tx, c.UserId, c.In.Id, c.Ct);
        if (found is null) return Error.NotFound();
        return found.Owner is { } o && o != c.UserId ? Error.Forbidden("item.owner_only", "Only the owner deletes a private item.") : Error.Conflict("item.changed", "The item changed meanwhile.");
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
public sealed class Complete(Zones zones, TimeProvider time) : ToolWrite<CompleteInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { Undo = typeof(RemoveCompletion), GoesOut = false };

    protected override async ValueTask<Result<Guid>> Write(Call<CompleteInput> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        if (c.In.On is { } on && (on > today || on.DayNumber < today.DayNumber - 365))
            return new Error(ErrorKind.Invalid, "invalid", "The day is in the future or more than a year back.", new Dictionary<string, string> { ["on"] = Validator.OutOfRange });
        // a call of an AI is recorded, and its Undo removes that completion: an id that exists already (the person's own earlier tick) is never "made" by the call
        if (c.Recording && (await c.Tx.QueryAsync("select 1 from completion where id = $1", r => r.GetInt32(0), c.Ct, c.In.CompletionId)).Count > 0)
            return Error.Conflict("completion.exists", "A completion with this id exists already.");
        if (await Items.TickAsync(c.Tx, c.UserId, zones.For(c.Caller), today, time.GetUtcNow(), c.In.ItemId, c.In.CompletionId, c.In.On, c.Ct) is { } refused) return refused;
        return c.In.CompletionId;
    }
}

/// <summary>The answer of <see cref="RemoveCompletion"/>: <see cref="Id"/> is the completion (what the undo needs), <see cref="ItemId"/> the item it belonged to.</summary>
public sealed record CompletionTaken(Guid Id, Guid ItemId);

/// <summary>Removes one completion of a visible item into the trash, where it waits ten minutes for its undo (scope rule 2: never silently). A one-off item opens again.</summary>
[Tool]
public sealed class RemoveCompletion : ToolWrite<Guid, CompletionTaken>
{
    // dangerous (it deletes history): so it asks every time, and base lets only a routine tool name an Undo
    public override ServiceInfo Info => new(Op.Write, "items.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<CompletionTaken>> Write(Call<Guid> c)
    {
        if (await Items.TakeCompletionAsync(c.Tx, c.UserId, c.In, c.Ct) is not { } item) return Error.NotFound();
        return new CompletionTaken(c.In, item);
    }
}

/// <summary>Puts a removed completion back exactly as it was: only for the person who removed it, only within ten minutes, only on an item they still see.</summary>
[Tool]
public sealed class RestoreCompletion : ToolWrite<Guid, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<Guid>> Write(Call<Guid> c)
    {
        var back = await c.Tx.QueryAsync($"""
            with back as (
                delete from completion_trash t using item i
                where i.id = t.item_id and {Visible.Item} and t.id = $2 and t.removed_by = $1 and t.removed_at >= now() - interval '10 minutes' returning t.*)
            insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source)
            select id, item_id, done_by, done_on, done_at, entered_at, due_on, source from back on conflict (id) do nothing returning item_id
            """, r => r.GetGuid(0), c.Ct, c.UserId, c.In);
        if (back.Count == 0) return Error.NotFound();
        await Items.HistoryChangedAsync(c.Tx, back[0], c.Ct, restored: true);
        return back[0];
    }
}

/// <param name="Resting">True: the area rests, its tasks stand in no list or number; left out it stays.</param>
/// <param name="Color">0 to 9, one of the ten category colours; -1 takes the colour away; left out it stays.</param>
public sealed record AreaInput(Guid? Id, string Name, string Icon, bool Household, int? Color = null, bool? Resting = null);

/// <summary>Makes or renames an area: the household's (any person) or the person's own. A name is unique per owner without regard to case.</summary>
[Tool]
public sealed class SaveArea : ToolWrite<AreaInput, Guid>
{
    public static readonly string[] Icons = ["home", "drop", "flame", "coffee", "paw", "child", "car", "heart", "pill", "cart", "bag", "gift", "plug", "sun", "folder", "file", "receipt", "list",
        "bed", "briefcase", "users", "user", "wallet", "card", "book", "monitor", "globe", "plane", "calendar", "star", "school", "phone"];

    public override ServiceInfo Info => new(Op.Write, "areas.write") { GoesOut = false };

    protected override Error? Validate(AreaInput input)
    {
        var v = new Validator();
        v.Text("name", input.Name, 60);
        v.OneOf("icon", input.Icon, Icons);
        if (input.Color is < -1 or > 9) v.Fail("color", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Write(Call<AreaInput> c)
    {
        // a new area has the owner the form says; a change keeps the area's real owner (the edit form does not say), so the name is checked against that one
        object? owner = c.In.Household ? null : c.UserId;
        var name = c.In.Name.Trim();
        if (c.In.Id is { } existing)
        {
            var found = await c.Tx.QueryAsync($"select a.owner_id from area a where {Visible.Area} and a.id = $2 for update", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), c.Ct, c.UserId, existing);
            if (found.Count == 0) return Error.NotFound();
            owner = found[0];
        }
        var taken = await c.Tx.QueryAsync("""
            select 1 from area where coalesce(owner_id, '00000000-0000-0000-0000-000000000000') = coalesce($1::uuid, '00000000-0000-0000-0000-000000000000') and lower(name) = lower($2) and id <> coalesce($3::uuid, '00000000-0000-0000-0000-000000000000')
            """, r => r.GetInt32(0), c.Ct, owner, name, c.In.Id);
        if (taken.Count > 0) return new Error(ErrorKind.Invalid, "invalid", "That name is taken.", new Dictionary<string, string> { ["name"] = "taken" });
        if (c.In.Id is not { } id)
        {
            var made = await InsertAsync(c.Tx, owner, name, c.In.Icon, c.In.Color, c.Ct);
            if (c.In.Resting == true) await c.Tx.ExecAsync("update area set resting = true where id = $1", c.Ct, made);
            return made;
        }
        await c.Tx.ExecAsync($"update area a set name = $3, icon = $4, color = case when $5::int is null then a.color else nullif($5::int, -1)::smallint end, resting = coalesce($6::boolean, a.resting) where {Visible.Area} and a.id = $2", c.Ct, c.UserId, id, name, c.In.Icon, c.In.Color, c.In.Resting);
        return id;
    }

    /// <summary>The one insert of an area (also "Aufräumen"): at the end, because the areas without a colour of their own take it from their place and a new one must not move them.</summary>
    internal static async ValueTask<Guid> InsertAsync(SqlTx tx, object? owner, string name, string icon, int? color, CancellationToken ct)
    {
        var made = Ids.New();
        await tx.ExecAsync("insert into area (id, owner_id, name, icon, color, sort) values ($1, $2, $3, $4, $5, (select coalesce(max(sort), -1) + 1 from area))", ct, made, owner, name, icon, color is >= 0 ? (short?)color : null);
        return made;
    }
}

/// <summary>Deletes an area (the household's, or one's own); its items stay, without an area.</summary>
[Tool]
public sealed class DeleteArea : ToolWrite<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "areas.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Write(Call<Guid> c)
    {
        // a Google list linked to the area is unlinked first (the one unlink: no delete is queued, the tasks stay at Google); only then the items lose their area
        await Todo.Google.GoogleUnlinking.EndForAreaAsync(c.Tx, c.UserId, c.In, c.Ct);
        return await c.Tx.ExecAsync($"delete from area a where {Visible.Area} and a.id = $2", c.Ct, c.UserId, c.In) == 1 ? new None() : Error.NotFound();
    }
}

/// <summary>The write rules of items that are more than one statement (SVC-01: logic takes the transaction).</summary>
internal static class Items
{
    /// <summary>A moment to the millisecond, so it can travel in an address (the undo of a bulk delete names it) and be found again.</summary>
    public static DateTimeOffset Moment(TimeProvider time)
    {
        var now = time.GetUtcNow();
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    /// <summary>
    /// Moves the live, top-level items of the person's sight to the bin with base's <see cref="Bin"/> on <c>item.owner_key</c> (decision 585): the keys are the person's own id and the household's, so a private item of another
    /// person, or one only shared with them, is never touched. A given <paramref name="version"/> must be the item's. The children go with their parent (they are not seen without it). Returns the ids put in the bin.
    /// </summary>
    public static async ValueTask<Guid[]> BinIdsAsync(SqlTx tx, Guid person, Guid[] ids, int? version, DateTimeOffset at, CancellationToken ct)
    {
        var live = await tx.QueryAsync($"select i.id from item i where {Visible.Item} and i.parent_id is null and i.id = any($2) and ($3::int is null or i.version = $3) order by i.id for update", r => r.GetGuid(0), ct, person, ids, version);
        var gone = new List<Guid>();
        foreach (var id in live) if (await Bin.DeleteAsync(tx, "item", id, "owner_key", BinKeys.For(person), at, ct)) gone.Add(id);
        return [.. gone];
    }

    /// <summary>How many items <see cref="BinIdsAsync"/> moved.</summary>
    public static async ValueTask<int> BinAsync(SqlTx tx, Guid person, Guid[] ids, int? version, DateTimeOffset at, CancellationToken ct) => (await BinIdsAsync(tx, person, ids, version, at, ct)).Length;

    /// <summary>
    /// Takes items out of the bin: the ones named, or all that went in at <paramref name="at"/> (a bulk delete's undo, found by that moment, then restored one by one); only within <see cref="Bin.Keep"/>, only ones whose owner key is the
    /// person's or the household's and that the person could see. Returns how many.
    /// </summary>
    public static async ValueTask<int> UnbinAsync(SqlTx tx, Guid person, Guid[]? ids, DateTimeOffset? at, DateTimeOffset now, CancellationToken ct)
    {
        var found = await tx.QueryAsync($"select i.id, i.parent_id, i.owner_key from item i where i.deleted_at is not null and {Visible.ItemInBin} and (($3::uuid[] is not null and i.id = any($3)) or ($2::timestamptz is not null and i.deleted_at = $2 and i.parent_id is null)) order by i.id", r => (Id: r.GetGuid(0), Parent: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Key: r.GetGuid(2)), ct, person, at, ids);
        var n = 0;
        foreach (var (id, parent, key) in found)
        {
            // a step is seen and restored through its parent (whoever sees the parent), so its own key stands for it; an item through the person's keys
            if (!await Bin.RestoreAsync(tx, "item", id, "owner_key", parent is null ? BinKeys.For(person) : [key], now, ct)) continue;
            n++;
            if (parent is not null) await ProjectChangedAsync(tx, id, ct);
        }
        return n;
    }

    /// <summary>
    /// One tick of an item the person sees: today, or an earlier day already checked by the caller (<paramref name="on"/>). The item is found through the visibility condition and locked; the due day it settles is worked out as the history stood.
    /// Null: written; else the error (<c>not found</c> for an item that is not the person's to see). The page's tick, the entry afterwards and the bulk "Done" all come here.
    /// </summary>
    public static async ValueTask<Error?> TickAsync(SqlTx tx, Guid user, TimeZoneInfo zone, DateOnly today, DateTimeOffset now, Guid itemId, Guid completionId, DateOnly? on, CancellationToken ct)
    {
        var later = on is { } past && past != today;
        var doneOn = on ?? today;
        var item = await LockAsync(tx, user, itemId, doneOn, later, ct);
        if (item is null) return Error.NotFound();
        var (row, before) = item.Value;
        // a task that is done or dropped is not ticked again, today or for an earlier day (a second completion would count twice); the same post twice (same completion id) is the idempotent path of AddCompletionAsync
        if (row.Rule is null && row.State != "open"
            && (await tx.QueryAsync("select 1 from completion where id = $1", r => r.GetInt32(0), ct, completionId)).Count == 0)
            return Error.Conflict("item.changed", "The item changed meanwhile.");
        // the due day it settles: for a tick the day it is due now; for a day before, the day it was due as the history stood before that day; nothing before the first day
        DateOnly? settles = row.Rule is { } r && row.StartsOn is { } s
            ? (later ? (doneOn < s ? null : Recurrence.Next(r, s, before.Done, before.Due)) : Recurrence.Next(r, s, row.LastDoneOn, row.LastDueOn))
            : row.DueOn;
        return await AddCompletionAsync(tx, user, itemId, completionId, doneOn, later ? Days.NoonOf(doneOn, zone) : now, now, settles, later ? "later" : "tap", ct);
    }

    /// <summary>
    /// The one save of an item, new (<see cref="ItemInput.Id"/> null) or changed: the page's form (<see cref="SaveItem"/>) and the AI's <c>update_item</c> both come here. The rules are those documented on <see cref="SaveItem"/>.
    /// </summary>
    public static async ValueTask<Result<Guid>> SaveAsync<T>(Call<T> c, ItemInput i, Zones zones, TimeProvider time)
    {
        if (i.Id is null)
        {
            var made = await Items.CreateAsync(c, i, zones, time);
            return made.Ok ? await AddLinesAsync(c, made.Value, i) : made;
        }
        var id = i.Id.Value;
        var found = await Family.LockAsync(c.Tx, c.UserId, id, c.Ct);
        if (found is null) return Error.NotFound();
        var foreign = found.Owner is { } o && o != c.UserId;          // a private item of another person that is shared with the writer
        if (foreign && i.Household && !i.KeepWhose) return Error.Forbidden("item.owner_only", "Only the owner makes a private item the household's.");
        var keep = foreign || i.KeepWhose;                             // whose and which area stay as they are
        var household = keep ? found.Owner is null : i.Household;
        if (!keep && await Items.AreaProblemAsync(c, i) is { } problem) return problem;
        var rule = i.Rule;
        object? owner = household ? null : c.UserId;
        var title = i.Title.Trim();
        var note = (i.Note ?? "").Trim();
        var holds = i.Holds;
        if (holds is null)
        {
            // an item with lines keeps holding; one that holds nothing yet but has children (a Google task with subtasks, before the import set it) becomes a checklist
            var kids = await c.Tx.QueryAsync("select p.holds is not null from item p where p.id = $1 and exists (select 1 from item k where k.parent_id = p.id and k.deleted_at is null)", r => r.GetBoolean(0), c.Ct, id);
            if (kids.Count > 0 && kids[0]) return new Error(ErrorKind.Invalid, "invalid", "The item still has lines or steps.", new Dictionary<string, string> { ["holds"] = "not_empty" });
            if (kids.Count > 0) holds = "checklist";
        }
        var changed = await c.Tx.ExecAsync($"""
            update item i set owner_id = case when $15 then i.owner_id else $3 end, area_id = case when $15 then i.area_id else $4 end, title = $5, note = $6, rule_kind = $7, rule_n = $8,
                   rule_unit = $9, rule_days = $10, starts_on = $11, due_on = $12, minutes = $13, holds = $16, priority = $17, min_part_minutes = $18, splittable = $19, not_before = $20, no_reminder = $21, due_time = $22,
                   state = case when $23 and i.state = 'done' then 'open' else i.state end,
                   version = i.version + 1, updated_at = now()
            where {Visible.Item} and i.parent_id is null and i.id = $2 and i.version = $14
            """, c.Ct, c.UserId, id, owner, i.AreaId, title, note, rule?.Kind, (short?)rule?.N, rule?.Unit, (short?)rule?.Days,
            rule is null ? null : i.StartsOn ?? Days.Today(zones, c.Caller, time), rule is null ? i.DueOn : null, (short?)i.Minutes, i.Version, keep, holds,
            (short)i.Priority, (short?)i.MinPart, i.Splittable, i.NotBefore, i.NoReminder, i.DueTime, rule is not null);
        if (changed != 1) return Error.Conflict("item.changed", "The item changed meanwhile.");
        if (!keep && (found.Owner is null) != household) await c.Tx.ExecAsync("update item k set owner_id = p.owner_id from item p where p.id = $1 and k.parent_id = p.id", c.Ct, id);      // a line or a step has its parent's owner
        if (!keep) await Items.WhoseChangedAsync(c.Tx, id, wasHousehold: found.Owner is null, nowHousehold: i.Household, c.Ct);
        if (rule is null) await c.Tx.ExecAsync("delete from item_rotation where item_id = $1", c.Ct, id);        // a rotation needs a chore: one that no longer comes back stops rotating
        if (i.ForWhom is { } who && await Items.ApplyWhoAsync(c.Tx, c.UserId, id, keep ? found.Owner : (household ? null : c.UserId), household, rule is not null, who, c.Ct) is { } problem2) return problem2;
        return await AddLinesAsync(c, id, i);
    }

    /// <summary>The lines or steps typed in the form's kind switcher: each is one child through the one insert of a line.</summary>
    static async ValueTask<Result<Guid>> AddLinesAsync<T>(Call<T> c, Guid id, ItemInput i)
    {
        foreach (var t in i.NewLines ?? [])
            if (await Lines.AddAsync(c.Tx, c.UserId, id, t, null, c.Ct) is { Ok: false } failed) return failed.Error!;
        return id;
    }

    /// <summary>The area must be one the writer sees, and a household item only sits in a household area (a private area's name must not show to everyone).</summary>
    public static async ValueTask<Error?> AreaProblemAsync<T>(Call<T> c, ItemInput i)
    {
        if (i.AreaId is not { } area) return null;
        var ok = await c.Tx.QueryAsync($"select a.owner_id is null from area a where {Visible.Area} and a.id = $2", r => r.GetBoolean(0), c.Ct, c.UserId, area);
        return ok.Count == 0 || (i.Household && !ok[0]) ? new Error(ErrorKind.Invalid, "invalid", "The area is not one this item may use.", new Dictionary<string, string> { ["area"] = "invalid" }) : null;
    }

    /// <summary>Tells the base that a tool call made an item, with the version it was left at (shown on "what my AI did"; the undo of the call finds the mark and refuses an item changed since). Does nothing for a page.</summary>
    public static async ValueTask RecordedAsync<T>(Call<T> c, Guid item, string title)
    {
        if (!c.Recording) return;
        var v = await c.Tx.QueryAsync("select version from item where id = $1", r => r.GetInt32(0), c.Ct, item);
        c.Changed("create", "item", item.ToString("D"), null, new System.Text.Json.Nodes.JsonObject { ["title"] = title, ["version"] = v[0] });
    }

    /// <summary>
    /// The version an item was left at by the AI call whose Undo the person is pressing right now, or null. The call's changes are marked undone by base inside THIS transaction (the press), so only a row changed by this very transaction counts (its <c>xmin</c> is the
    /// current transaction): an older press, or a call called by itself, finds nothing, and a press is used up once, however the item was restored in between.
    /// </summary>
    public static async ValueTask<int?> ClaimedAsync(SqlTx tx, Guid person, string[] tools, Guid item, CancellationToken ct)
    {
        var rows = await tx.QueryAsync("select after_json::text from ai_changes where user_id = $1 and tool = any($2) and entity_id = $3 and undone_at is not null and xmin = pg_current_xact_id()::xid order by id desc limit 1",
            r => r.IsDBNull(0) ? null : r.GetString(0), ct, person, tools, item.ToString("D"));
        if (rows.Count == 0 || rows[0] is null) return null;
        try { return System.Text.Json.JsonDocument.Parse(rows[0]!).RootElement.GetProperty("version").GetInt32(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>Makes a new item (the one place that does; the page's form and the AI's tool both come here).</summary>
    public static async ValueTask<Result<Guid>> CreateAsync<T>(Call<T> c, ItemInput i, Zones zones, TimeProvider time)
    {
        if (await AreaProblemAsync(c, i) is { } problem) return problem;
        var made = await InsertAsync(c.Tx, c.UserId, i, i.Rule is null ? null : i.StartsOn ?? Days.Today(zones, c.Caller, time), c.Ct);
        if (i.ForWhom is { } who && await ApplyWhoAsync(c.Tx, c.UserId, made, i.Household ? null : c.UserId, i.Household, i.Rule is not null, who, c.Ct) is { } whoProblem) return whoProblem;
        return made;
    }

    /// <summary>
    /// The one insert of an item, for <paramref name="person"/> (the owner of a private one, always its maker). The checks are the caller's: <see cref="CreateAsync"/> (a page, the AI) after the person's own session,
    /// and the door of calendar (<see cref="CreateFromCalendar"/>) after it found the person by the hub's sub. <paramref name="starts"/> is the first day of a chore (none for a one-off item).
    /// </summary>
    public static async ValueTask<Guid> InsertAsync(SqlTx tx, Guid person, ItemInput i, DateOnly? starts, CancellationToken ct)
    {
        var rule = i.Rule;
        var made = Ids.New();
        await tx.ExecAsync("""
            insert into item (id, owner_id, area_id, title, note, rule_kind, rule_n, rule_unit, rule_days, starts_on, due_on, minutes, created_by, holds, priority, min_part_minutes, splittable, not_before, no_reminder, due_time)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20)
            """, ct, made, i.Household ? null : person, i.AreaId, i.Title.Trim(), (i.Note ?? "").Trim(), rule?.Kind, (short?)rule?.N, rule?.Unit, (short?)rule?.Days,
            starts, rule is null ? i.DueOn : null, (short?)i.Minutes, person, i.Holds,
            (short)i.Priority, (short?)i.MinPart, i.Splittable, i.NotBefore, i.NoReminder, i.DueTime);
        return made;
    }

    /// <summary>The "Who" part of a saved item: the sharing (only a private item, only by its owner, only when asked), then who it is given to, checked against that sharing. Null: fine; else the error.</summary>
    public static async ValueTask<Error?> ApplyWhoAsync(SqlTx tx, Guid me, Guid item, Guid? owner, bool household, bool chore, ItemWho who, CancellationToken ct)
    {
        if (!household && owner == me && who.Share is { } share && await Family.ApplySharingAsync(tx, me, item, share, ct) is { } shareProblem) return shareProblem;
        return await Family.ApplyAssignmentAsync(tx, item, owner, chore, who.Assignee, who.Rotation, ct);
    }

    /// <summary>
    /// After the owner (or an adult, for a household item) changed whose an item is: household to private clears its assignee and its rotation (the person gives it again, to who may have it);
    /// private to household removes its shares (everyone sees it now).
    /// </summary>
    public static async ValueTask WhoseChangedAsync(SqlTx tx, Guid item, bool wasHousehold, bool nowHousehold, CancellationToken ct)
    {
        if (wasHousehold && !nowHousehold)
        {
            await tx.ExecAsync("update item set assignee_id = null where id = $1", ct, item);
            await tx.ExecAsync("delete from item_rotation where item_id = $1", ct, item);
        }
        else if (!wasHousehold && nowHousehold) await tx.ExecAsync("delete from item_share where item_id = $1", ct, item);
    }

    /// <summary>
    /// Locks a visible item and reads it with its history; for an entry afterwards also the newest day done and settled BEFORE that day (what the item stood at then).
    /// Null: not found (or another person's private item).
    /// </summary>
    public static async ValueTask<(ItemRow Row, (DateOnly? Done, DateOnly? Due) Before)?> LockAsync(SqlTx tx, Guid me, Guid id, DateOnly day, bool later, CancellationToken ct)
    {
        // one order of locks everywhere: the parent first (a step's project), then the item (Lists.cs locks the project, then its steps)
        await tx.ExecAsync($"select 1 from item p where p.id = (select i.parent_id from item i where {Visible.Item} and i.id = $2) for update", ct, me, id);
        // a line of a checklist is no completion's item (its tick is its state); a top item and a step of a project are
        var locked = await tx.QueryAsync($"select 1 from item i where {Visible.Item} and i.id = $2 and not exists (select 1 from item p where p.id = i.parent_id and p.holds = 'checklist') for update", r => r.GetInt32(0), ct, me, id);
        if (locked.Count == 0) return null;
        var rows = await tx.QueryAsync($"select {ItemSql.Columns} from item i {ItemSql.Joins} where i.id = $1", ItemSql.Read, ct, id);
        (DateOnly? Done, DateOnly? Due) before = (null, null);
        if (later)
        {
            var b = await tx.QueryAsync("select max(done_on) filter (where source <> 'series'), max(due_on) from completion where item_id = $1 and done_on < $2",
                r => (r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(1)), ct, id, day);
            before = b[0];
        }
        return (rows[0], before);
    }

    /// <summary>
    /// Writes one completion of an item the caller has locked and seen, and everything that follows from it (the one place that does: a tick of a page, an entry afterwards, and a report of calendar all come here).
    /// <c>insert … on conflict (id) do nothing</c>, then the row of that id must be of this item and this person, else <c>invalid</c>: a re-used or guessed id never says "done" for nothing and never touches another row.
    /// Then the version grows, a one-off item is done, a chore's lines open again, a project's state follows its steps. Null: written (or already there as the same person's); else the error.
    /// </summary>
    public static async ValueTask<Error?> AddCompletionAsync(SqlTx tx, Guid person, Guid item, Guid completion, DateOnly doneOn, DateTimeOffset doneAt, DateTimeOffset enteredAt, DateOnly? settles, string source, CancellationToken ct)
    {
        await tx.ExecAsync("""
            insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source) values ($1, $2, $3, $4, $5, $6, $7, $8) on conflict (id) do nothing
            """, ct, completion, item, person, doneOn, doneAt, enteredAt, settles, source);
        var mine = await tx.QueryAsync("select item_id = $2 and done_by = $3 from completion where id = $1", r2 => r2.GetBoolean(0), ct, completion, item, person);
        if (mine.Count == 0 || !mine[0]) return Error.Invalid("invalid", "That completion id belongs to something else.");
        await tx.ExecAsync("update item set version = version + 1, state = case when rule_kind is null then 'done' else state end, updated_at = now() where id = $1", ct, item);
        await ChoreDoneAsync(tx, item, doneOn, ct);
        await ProjectChangedAsync(tx, item, ct);
        return null;
    }

    /// <summary>
    /// Moves one completion of an item the person sees into the trash (where it waits ten minutes for its undo) and lets the item's history follow (<see cref="HistoryChangedAsync"/>). The id of the item, or null when the completion is not one of an item the person sees.
    /// The one removal: the tool <see cref="RemoveCompletion"/> and the door's <c>undone</c> both come here.
    /// </summary>
    public static async ValueTask<Guid?> TakeCompletionAsync(SqlTx tx, Guid person, Guid completion, CancellationToken ct)
    {
        await tx.ExecAsync("delete from completion_trash where removed_at < now() - interval '10 minutes'", ct);
        var moved = await tx.QueryAsync($"""
            with gone as (delete from completion k using item i where i.id = k.item_id and {Visible.Item} and k.id = $2 returning k.*)
            insert into completion_trash (id, item_id, done_by, done_on, done_at, entered_at, due_on, source, removed_by)
            select id, item_id, done_by, done_on, done_at, entered_at, due_on, source, $1 from gone returning item_id
            """, r => r.GetGuid(0), ct, person, completion);
        if (moved.Count == 0) return null;
        await HistoryChangedAsync(tx, moved[0], ct);
        return moved[0];
    }

    /// <summary>The time zone of a person as their sign-in would know it (their choice, else their device's, else the installation's): for work that has no session of theirs to read it from (the door of calendar, the import).</summary>
    public static async ValueTask<TimeZoneInfo> ZoneOfAsync(SqlTx tx, Zones zones, Guid person, CancellationToken ct)
    {
        var rows = await tx.QueryAsync("""
            select (select value #>> '{}' from user_settings where user_id = $1 and key = 'zone'), (select value #>> '{}' from user_settings where user_id = $1 and key = 'zone_device')
            """, r => (Choice: r.IsDBNull(0) ? null : r.GetString(0), Device: r.IsDBNull(1) ? null : r.GetString(1)), ct, person);
        return zones.Of(rows[0].Choice, rows[0].Device);
    }

    /// <summary>
    /// After a removal or a restore: the version grows. A one-off item opens when its last completion is removed, and is done again when a restore brings back its only one; any other removal or restore leaves the state as it is, so
    /// old completions of an item that was a chore never close an open task (docs/DECISIONS.md, 2026-12-13).
    /// </summary>
    public static async ValueTask HistoryChangedAsync(SqlTx tx, Guid item, CancellationToken ct, bool restored = false)
    {
        await tx.ExecAsync("select 1 from item where id = (select parent_id from item where id = $1) for update", ct, item);      // the parent first, then the item (one order of locks)
        await tx.ExecAsync("""
            update item set version = version + 1, updated_at = now(),
                   state = case when rule_kind is not null or state = 'dropped' then state
                                when not exists (select 1 from completion where item_id = $1) then 'open'
                                when $2 and (select count(*) from completion where item_id = $1) = 1 then 'done'
                                else state end
            where id = $1
            """, ct, item, restored);
        await ProjectChangedAsync(tx, item, ct);
    }

    /// <summary>
    /// A chore that holds a checklist is done: its ticked lines open again for the next time (a tick of a line is its state, never a completion; docs/DECISIONS.md, 2026-12-04). Only when the new
    /// completion is the newest (a day entered afterwards, before a later one, leaves the lines as they are), and a taken-back completion does not close them again. Does nothing for any other item.
    /// </summary>
    public static async ValueTask ChoreDoneAsync(SqlTx tx, Guid item, DateOnly doneOn, CancellationToken ct) =>
        await tx.ExecAsync("""
            update item k set state = 'open', updated_at = now() from item p
            where p.id = $1 and p.rule_kind is not null and k.parent_id = p.id and k.deleted_at is null and k.state = 'done'
              and not exists (select 1 from completion c where c.item_id = p.id and c.done_on > $2)
            """, ct, item, doneOn);

    /// <summary>
    /// After a step of a project was ticked, taken back, added or deleted (<paramref name="step"/> is the step; any other item does nothing): the project is done exactly while it has steps and none is open.
    /// The parent row is locked first, so two last ticks at once cannot both count an open step and leave the project open. A project closed BY HAND (it has a completion of its own) opens again only when a
    /// step is <paramref name="added"/>. The state changes without a new version: the project's form must not be refused for a change it did not make (the page shows the state, nothing else reads it).
    /// </summary>
    public static async ValueTask ProjectChangedAsync(SqlTx tx, Guid step, CancellationToken ct, bool added = false)
    {
        await tx.ExecAsync("select 1 from item where id = (select parent_id from item where id = $1) for update", ct, step);
        await tx.ExecAsync("""
            update item p set state = case when p.state = 'open' then 'done' else 'open' end, updated_at = now()
            where p.id = (select parent_id from item where id = $1) and p.holds = 'project' and p.state <> 'dropped'
              and exists (select 1 from item k where k.parent_id = p.id and k.deleted_at is null)
              and (p.state = 'open') = not exists (select 1 from item k where k.parent_id = p.id and k.deleted_at is null and k.state <> 'done')
              and (p.state = 'open' or $2 or not exists (select 1 from completion c where c.item_id = p.id))
            """, ct, step, added);
    }
}
