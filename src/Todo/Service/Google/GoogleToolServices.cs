using Base.Core;
using Base.Service;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Google;

/// <param name="ListId">The id of the list in Todo.</param>
public sealed record AiWriteInput(Guid ListId, bool On);

/// <summary>Sets the switch "the AI may write here" of one linked list of the person. A list that is not linked has none; an unlink sets it back to off (<see cref="GoogleUnlinking"/>).</summary>
[NoTool("Only the person opens a Google list for the AI, on the page.")]
public sealed class SaveGoogleAiWrite : Service<AiWriteInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<None>> Run(Call<AiWriteInput> c) =>
        await c.Tx.ExecAsync("update google_list set ai_write = $3 where id = $2 and user_id = $1 and chosen", c.Ct, c.UserId, c.In.ListId, c.In.On) == 1 ? new None() : Error.NotFound();
}

/// <summary>One item for a Google list. <see cref="Id"/> null makes a new one (then <see cref="Title"/> and <see cref="AreaId"/>, the area of the list, are needed); else the item is changed as <see cref="UpdateItem"/> does, only what is named, with the <see cref="Version"/> read last. <see cref="Done"/> ticks it off for today.</summary>
public sealed record GoogleItemInput(
    Guid? Id = null, int? Version = null, string? Title = null, string? Note = null, Guid? AreaId = null, DateOnly? DueOn = null, TimeOnly? Time = null, string? Comes = null, int? N = null, string? Unit = null, int? Days = null,
    DateOnly? StartsOn = null, int? Minutes = null, int? Priority = null, bool Done = false)
{
    public AddItemInput ToNew() => new(Title ?? "", Note ?? "", false, AreaId, DueOn, Comes ?? "once", N, Unit, Days ?? 0, StartsOn, Minutes, null, Priority, Time);

    public UpdateItemInput ToChange() => new(Id!.Value, Version ?? 0, Title, Note, AreaId, DueOn, Time, Comes, N, Unit, Days, StartsOn, Minutes, Priority);

    /// <summary>Whether anything but the tick is asked for.</summary>
    public bool Changes => this != new GoogleItemInput(Id, Version, Done: Done);
}

/// <summary>
/// The AI's way to add or change ONE item in a Google list that the person has not opened for it: the change goes to Google, so the person approves exactly these values each time (<see cref="ServiceInfo.GoesOut"/>). The same save as <see cref="AddItem"/> and
/// <see cref="UpdateItem"/>. It never deletes at Google: moving the item out of its list is refused (<see cref="TakeOutOfGoogle"/>).
/// </summary>
[Tool]
public sealed class WriteGoogleItem(Zones zones, TimeProvider time) : ToolWrite<GoogleItemInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = true };

    public override GoogleYes Yes => GoogleYes.Change;

    protected override Error? Validate(GoogleItemInput i)
    {
        var v = new Validator();
        if (i.Id is null)
        {
            if (i.AreaId is null) v.Fail("areaId", Validator.Required);
            return v.Error ?? i.ToNew().ToItem().Check();
        }
        if (i.Changes && i.Version is null) v.Fail("version", Validator.Required);
        if (!i.Changes && !i.Done) v.Fail("title", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Write(Call<GoogleItemInput> c)
    {
        var i = c.In;
        var saved = i.Id is null ? await Items.CreateAsync(c, i.ToNew().ToItem(), zones, time) : i.Changes ? await UpdateItem.ChangeAsync(c, i.ToChange(), zones, time) : i.Id.Value;
        if (!saved.Ok) return saved;
        if (i.Id is null) await Items.RecordedAsync(c, saved.Value, i.Title!);
        if (i.Done && await Items.TickAsync(c.Tx, c.UserId, zones.For(c.Caller), Days.Today(zones, c.Caller, time), time.GetUtcNow(), saved.Value, Ids.New(), null, c.Ct) is { } refused) return refused;
        return saved;
    }
}

/// <param name="Ids">The items to take out (at most <see cref="BulkInput.Max"/>).</param>
/// <param name="Target">The area they go to; null: none.</param>
public sealed record TakeOutInput(Guid[] Ids, Guid? Target = null);

/// <summary>
/// The AI's one way to take items out of a linked Google list: the items stay in Todo (in another area, or in none) and their tasks are deleted at Google, so the person approves exactly these items each time. All or nothing: when one of them is not the
/// person's own item in a linked list, nothing changes.
/// </summary>
[Tool]
public sealed class TakeOutOfGoogle : ToolWrite<TakeOutInput, BulkResult>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { Danger = Danger.Dangerous, GoesOut = true };

    public override GoogleYes Yes => GoogleYes.Delete;

    protected override Error? Validate(TakeOutInput input) => new BulkInput(input.Ids).Check();

    protected override async ValueTask<Result<BulkResult>> Write(Call<TakeOutInput> c)
    {
        var ids = c.In.Ids.Distinct().ToArray();
        var there = await c.Tx.QueryAsync($"""
            select i.id from item i join google_list l on l.area_id = i.area_id and l.user_id = i.owner_id and l.chosen
            where {Visible.Item} and i.owner_id = $1 and i.parent_id is null and i.state <> 'dropped' and i.id = any($2) and i.area_id is distinct from $3 for update of i
            """, r => r.GetGuid(0), c.Ct, c.UserId, ids, c.In.Target);
        if (there.Count != ids.Length) return Error.Conflict("google.not_in_list", $"Nothing was changed. {ids.Length - there.Count} of {ids.Length} are not the person's items in a Google list, or would stay in it.");
        return await SetAreaOfItems.SetAsync(c.Tx, c.UserId, ids, c.In.Target, c.Ct);
    }
}
