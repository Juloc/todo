using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>The items a bulk act names (at most <see cref="Max"/>), and what the act needs: the person or the area (null: nobody, no area), or the day.</summary>
/// <param name="Ids">The chosen items. Only the ones the person sees are touched: every statement names the visibility condition (DATA-03), the rest are counted as skipped.</param>
public sealed record BulkInput(Guid[] Ids, Guid? Target = null, DateOnly? Day = null)
{
    public const int Max = 200;

    public Error? Check()
    {
        var v = new Validator();
        if (Ids is null || Ids.Length == 0) v.Fail("ids", Validator.Required);
        else if (Ids.Length > Max) v.Fail("ids", Validator.OutOfRange);
        return v.Error;
    }
}

/// <param name="Changed">How many items the act changed.</param>
/// <param name="Skipped">How many it left alone: not seen by the person, already done, or not allowed (a private item of another person that is only shared with them).</param>
/// <param name="At">The moment of the act, so its Undo can name everything it did (a delete: when the items went into the bin).</param>
public sealed record BulkResult(int Changed, int Skipped, DateTimeOffset? At = null);

/// <summary>The one meaning of "move to a day" (review AI-7): of the given items the person sees, the open top-level ones move to the day. A task gets its due day (and its "not before" is pulled back to it), a chore its start day; the version goes up. A chore on weekdays is only ever due on one of its days, so it starts on the first of them from the chosen day on (which also anchors the week of "every n weeks" there: moved on a Friday, a fortnightly Thursday is due the next Thursday, not the one after). The bulk move and the weekly card's "today" and "later" both call it, so a rule about the day is made once.</summary>
public static class ItemDay
{
    /// <returns>How many items moved; one the person does not see, or that is not open, is left alone.</returns>
    public static async ValueTask<int> MoveAsync(SqlTx tx, Guid userId, Guid[] ids, DateOnly day, CancellationToken ct) => await tx.ExecAsync($"""
        update item i set due_on = case when i.rule_kind is null then $3 else i.due_on end,
               starts_on = case when i.rule_kind is null then i.starts_on
                                when i.rule_kind = 'weekdays' and i.rule_days & 127 <> 0 then $3 + (select min(k) from generate_series(0, 6) k where i.rule_days::int & (1 << (extract(isodow from $3 + k)::int - 1)) <> 0)
                                else $3 end,
               not_before = case when i.rule_kind is null and i.not_before > $3 then $3 else i.not_before end, version = i.version + 1, updated_at = now()
        where {Visible.Item} and i.parent_id is null and i.state = 'open' and i.id = any($2)
        """, ct, userId, ids, day);
}

/// <summary>Ticks the chosen items off for today (the page's bar of the list, "Done"). An item done today already, and a line of a checklist, is left alone.</summary>
[Tool]
public sealed class CompleteItems(Zones zones, TimeProvider time) : ToolWrite<BulkInput, BulkResult>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override Error? Validate(BulkInput input) => input.Check();

    protected override async ValueTask<Result<BulkResult>> Write(Call<BulkInput> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var zone = zones.For(c.Caller);
        var now = Items.Moment(time);      // one moment for all: the Undo of the notice finds them by it
        int changed = 0, skipped = 0;
        foreach (var id in c.In.Ids.Distinct())
        {
            var rows = await c.Tx.QueryAsync($"select {ItemSql.Columns} from item i {ItemSql.CallerJoins} where {Visible.Item} and i.parent_id is null and i.id = $2", ItemSql.Read, c.Ct, c.UserId, id);
            if (rows.Count == 0 || ListItems.IsDone(rows[0], today) || rows[0].Paused) { skipped++; continue; }
            if (await Items.TickAsync(c.Tx, c.UserId, zone, today, now, id, Ids.New(), null, c.Ct) is not null) skipped++; else changed++;
        }
        return new BulkResult(changed, skipped, now);
    }
}

/// <summary>Moves the chosen items to a day: a task's due day, a chore's first day (the same as the weekly card's "later"). A private item only its owner or a person it is shared with moves, as for a change of the item. A task's "not before" day never stays after its new due day (the form's rule, docs/DECISIONS.md, 2026-12-05).</summary>
[Tool(Main = true)]
public sealed class MoveItems(Zones zones, TimeProvider time) : ToolWrite<BulkInput, BulkResult>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override Error? Validate(BulkInput input)
    {
        if (input.Check() is { } wrong) return wrong;
        var v = new Validator();
        if (input.Day is null) v.Fail("day", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<BulkResult>> Write(Call<BulkInput> c)
    {
        var day = c.In.Day!.Value;
        var today = Days.Today(zones, c.Caller, time);
        if (day < today.AddDays(-1) || day > today.AddDays(730)) return new Error(ErrorKind.Invalid, "invalid", "The day is out of range.", new Dictionary<string, string> { ["day"] = Validator.OutOfRange });
        var ids = c.In.Ids.Distinct().ToArray();
        var at = Items.Moment(time);
        await BulkBefore.KeepAsync(c.Tx, c.UserId, at, ids, c.Ct);
        var changed = await ItemDay.MoveAsync(c.Tx, c.UserId, ids, day, c.Ct);
        await BulkBefore.SealAsync(c.Tx, c.UserId, at, c.Ct);
        return new BulkResult(changed, ids.Length - changed, at);
    }
}

/// <summary>"Ohne Tag" of a selection: the open tasks among them lose their day and time. A repeating item has a day and is left alone.</summary>
[NoTool("the tools have update_item")]
public sealed class ClearDayOfItems(TimeProvider time) : ToolWrite<BulkInput, BulkResult>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override Error? Validate(BulkInput input) => input.Check();

    protected override async ValueTask<Result<BulkResult>> Write(Call<BulkInput> c)
    {
        var ids = c.In.Ids.Distinct().ToArray();
        var at = Items.Moment(time);
        await BulkBefore.KeepAsync(c.Tx, c.UserId, at, ids, c.Ct);
        var changed = await c.Tx.ExecAsync($"""
            update item i set due_on = null, due_time = null, version = i.version + 1, updated_at = now()
            where {Visible.Item} and i.parent_id is null and i.state = 'open' and i.rule_kind is null and i.id = any($2)
            """, c.Ct, c.UserId, ids);
        await BulkBefore.SealAsync(c.Tx, c.UserId, at, c.Ct);
        return new BulkResult(changed, ids.Length - changed, at);
    }
}

/// <summary>Puts the chosen items into an area (or into none). A private item that is only shared with the person is skipped (only its owner files it, as in the item's form). The area must be one the person may use, and an item of the household only sits in a household area, as in the item's form.</summary>
[Tool]
public sealed class SetAreaOfItems(TimeProvider time) : ToolWrite<BulkInput, BulkResult>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override Error? Validate(BulkInput input) => input.Check();

    protected override async ValueTask<Result<BulkResult>> Write(Call<BulkInput> c)
    {
        var ids = c.In.Ids.Distinct().ToArray();
        var at = Items.Moment(time);
        await BulkBefore.KeepAsync(c.Tx, c.UserId, at, ids, c.Ct);
        var result = await SetAsync(c.Tx, c.UserId, ids, c.In.Target, c.Ct);
        if (!result.Ok) return result;
        await BulkBefore.SealAsync(c.Tx, c.UserId, at, c.Ct);
        return result.Value with { At = at };
    }

    /// <summary>The one move of items into an area (null: out of any), also for <see cref="Todo.Google.TakeOutOfGoogle"/>.</summary>
    internal static async ValueTask<Result<BulkResult>> SetAsync(SqlTx tx, Guid user, Guid[] ids, Guid? target, CancellationToken ct)
    {
        if (target is { } area)
        {
            var ok = await tx.QueryAsync($"select a.owner_id is null from area a where {Visible.Area} and a.id = $2", r => r.GetBoolean(0), ct, user, area);
            if (ok.Count == 0) return new Error(ErrorKind.Invalid, "invalid", "The area is not one this person may use.", new Dictionary<string, string> { ["area"] = Validator.NotValid });
            var n = await tx.ExecAsync($"""
                update item i set area_id = $3, version = i.version + 1, updated_at = now()
                where {Visible.Item} and i.parent_id is null and i.id = any($2) and {Visible.ItemMayChangeArea} and (i.owner_id is not null or $4)
                """, ct, user, ids, area, ok[0]);
            return new BulkResult(n, ids.Length - n);
        }
        var cleared = await tx.ExecAsync($"update item i set area_id = null, version = i.version + 1, updated_at = now() where {Visible.Item} and i.parent_id is null and i.id = any($2) and {Visible.ItemMayChangeArea}", ct, user, ids);
        return new BulkResult(cleared, ids.Length - cleared);
    }
}

/// <summary>Gives the chosen items to a person (or to nobody in particular). The person is checked as in the item's form (a person of the household; for a private item its owner or a person it is shared with); an item that cannot be given to them is skipped.</summary>
[Tool]
public sealed class AssignItems(TimeProvider time) : ToolWrite<BulkInput, BulkResult>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override Error? Validate(BulkInput input) => input.Check();

    protected override async ValueTask<Result<BulkResult>> Write(Call<BulkInput> c)
    {
        int changed = 0, skipped = 0;
        var at = Items.Moment(time);
        await BulkBefore.KeepAsync(c.Tx, c.UserId, at, c.In.Ids.Distinct().ToArray(), c.Ct);
        foreach (var id in c.In.Ids.Distinct())
        {
            var found = await Family.LockAsync(c.Tx, c.UserId, id, c.Ct);
            if (found is null || await Family.ApplyAssignmentAsync(c.Tx, id, found.Owner, found.Chore, c.In.Target, [], c.Ct) is not null) { skipped++; continue; }
            await c.Tx.ExecAsync("update item set version = version + 1, updated_at = now() where id = $1", c.Ct, id);
            changed++;
        }
        await BulkBefore.SealAsync(c.Tx, c.UserId, at, c.Ct);
        return new BulkResult(changed, skipped, at);
    }
}

/// <summary>Moves the chosen items to the bin (no question; the toast offers Undo, decision 484). A household item any adult may delete; a private item only its owner, so one that is only shared with the person is skipped, like <see cref="DeleteItem"/>.</summary>
[Tool]
public sealed class DeleteItems(TimeProvider time) : ToolWrite<BulkInput, BulkResult>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(BulkInput input) => input.Check();

    protected override async ValueTask<Result<BulkResult>> Write(Call<BulkInput> c)
    {
        var ids = c.In.Ids.Distinct().ToArray();
        var at = Items.Moment(time);
        var gone = await Items.BinAsync(c.Tx, c.UserId, ids, null, at, c.Ct);
        return new BulkResult(gone, ids.Length - gone, at);
    }
}
