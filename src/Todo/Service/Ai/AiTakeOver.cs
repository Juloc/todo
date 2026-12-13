using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;
using Todo.Services;

namespace Todo.Ai;

/// <summary>
/// Takes over the steps the person kept (and may have edited) in a proposal, exactly as they were posted: each is a step of the item through the one insert of a step (<see cref="Lines.AddAsync"/>), in the order given. A task that holds nothing
/// yet becomes a project (the steps are what it holds); a chore or a checklist cannot take steps. One transaction: all steps or none.
/// </summary>
[NoTool("the person's confirmation on a page")]
public sealed class TakeOverSteps : Service<TakeStepsInput, int>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(TakeStepsInput input)
    {
        var v = new Validator();
        if (input.Steps is null || input.Steps.Length == 0 || input.Steps.Length > AiAnswers.MaxSteps) v.Fail("steps", Validator.OutOfRange);
        else
            for (var k = 0; k < input.Steps.Length; k++)
            {
                v.Text("title" + (k + 1), input.Steps[k].Title, 200);
                if (input.Steps[k].Minutes is { } m && (m < 1 || m > 600)) v.Fail("minutes" + (k + 1), Validator.OutOfRange);
            }
        return v.Error;
    }

    protected override async ValueTask<Result<int>> Run(Call<TakeStepsInput> c)
    {
        var found = await c.Tx.QueryAsync($"select i.holds, i.rule_kind is not null from item i where {Visible.Item} and i.parent_id is null and i.id = $2 and i.state = 'open' for update",
            r => (Holds: r.IsDBNull(0) ? null : r.GetString(0), Chore: r.GetBoolean(1)), c.Ct, c.UserId, c.In.Item);
        if (found.Count == 0) return Error.NotFound();
        if (found[0].Chore || found[0].Holds == "checklist") return new Error(ErrorKind.Invalid, "invalid", "Only a task or a project takes steps.", new Dictionary<string, string> { ["holds"] = Validator.NotValid });
        if (found[0].Holds is null) await c.Tx.ExecAsync("update item set holds = 'project', version = version + 1, updated_at = now() where id = $1", c.Ct, c.In.Item);
        foreach (var s in c.In.Steps)
            if (await Lines.AddAsync(c.Tx, c.UserId, c.In.Item, s.Title, s.Minutes, c.Ct) is { Ok: false } failed) return failed.Error!;
        return c.In.Steps.Length;
    }
}

/// <summary>
/// Writes the area and the size the person confirmed, and only where the item still has none (a proposal never overwrites). The item must be one the person sees; its area is the owner's to choose (not for another person's private item) and a
/// household item only sits in a household area, and the area must be one the person may use.
/// </summary>
[NoTool("the person's confirmation on a page")]
public sealed class ApplyFill : Service<ApplyFillInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(ApplyFillInput input)
    {
        var v = new Validator();
        if (input.Minutes is { } m && (m < 1 || m > 600)) v.Fail("minutes", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ApplyFillInput> c)
    {
        var found = await c.Tx.QueryAsync($"select i.owner_id, i.area_id, i.minutes from item i where {Visible.Item} and i.parent_id is null and i.id = $2 for update",
            r => (Owner: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Area: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Minutes: r.IsDBNull(2) ? (int?)null : r.GetInt16(2)), c.Ct, c.UserId, c.In.Item);
        if (found.Count == 0) return Error.NotFound();
        var item = found[0];
        Guid? area = null;
        if (c.In.AreaId is { } wanted && item.Area is null && (item.Owner is null || item.Owner == c.UserId))
        {
            var ok = await c.Tx.QueryAsync($"select a.owner_id is null from area a where {Visible.Area} and a.id = $2", r => r.GetBoolean(0), c.Ct, c.UserId, wanted);
            if (ok.Count == 0 || (item.Owner is null && !ok[0])) return new Error(ErrorKind.Invalid, "invalid", "The area is not one this item may use.", new Dictionary<string, string> { ["area"] = "invalid" });
            area = wanted;
        }
        int? minutes = c.In.Minutes is { } size && item.Minutes is null ? size : null;
        if (area is null && minutes is null) return new None();
        await c.Tx.ExecAsync("update item set area_id = coalesce($2, area_id), minutes = coalesce($3, minutes), version = version + 1, updated_at = now() where id = $1", c.Ct, c.In.Item, area, (short?)minutes);
        return new None();
    }
}

/// <summary>
/// What the person does with one line of the weekly card (docs/ARCHITECTURE.md, section 13), each a plain edit of the item they see: "today" (a task is due today; a chore has none, it is refused), "later" (a week from today: a task's day, a chore's
/// start), "drop" (the item is archived, not deleted: its state is "dropped" and "restore" brings it back, the card keeps the line for that), "restore". The entry must be the caller's own.
/// </summary>
[NoTool("the person's own choice on their card")]
public sealed class WeekCardAct(Zones zones, TimeProvider time) : Service<WeekActInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(WeekActInput input)
    {
        var v = new Validator();
        v.OneOf("act", input.Act, WeekActInput.Acts);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<WeekActInput> c)
    {
        var found = await c.Tx.QueryAsync($"""
            select e.item_id, e.state, i.rule_kind is not null, i.state from ai_week_entry e join item i on i.id = e.item_id
            where e.id = $2 and e.user_id = $1 and {Visible.Item} for update of i
            """, r => (Item: r.GetGuid(0), Entry: r.GetString(1), Chore: r.GetBoolean(2), State: r.GetString(3)), c.Ct, c.UserId, c.In.Entry);
        if (found.Count == 0) return Error.NotFound();
        var f = found[0];
        var today = Days.Today(zones, c.Caller, time);
        switch (c.In.Act)
        {
            case "today":
                if (f.Entry != "open" || f.State != "open") return Error.Conflict("ai.week_state", "The line is not open.");
                if (f.Chore) return Error.Conflict("ai.week_chore_today", "A chore has no day to set.");          // the card shows no "today" for a chore (owner, 13 Dec); nothing is written, the line stays open
                await c.Tx.ExecAsync("update item set due_on = $2, version = version + 1, updated_at = now() where id = $1", c.Ct, f.Item, today);
                await Entry(c, "today");
                break;
            case "later":
                if (f.Entry != "open" || f.State != "open") return Error.Conflict("ai.week_state", "The line is not open.");
                if (f.Chore) await c.Tx.ExecAsync("update item set starts_on = $2, version = version + 1, updated_at = now() where id = $1", c.Ct, f.Item, today.AddDays(7));
                else await c.Tx.ExecAsync("update item set due_on = $2, version = version + 1, updated_at = now() where id = $1", c.Ct, f.Item, today.AddDays(7));
                await Entry(c, "later");
                break;
            case "drop":
                if (f.Entry != "open" || f.State != "open") return Error.Conflict("ai.week_state", "The line is not open.");
                if (await c.Tx.ExecAsync($"update item i set state = 'dropped', version = version + 1, updated_at = now() where i.id = $2 and {Visible.ItemRemovable}", c.Ct, c.UserId, f.Item) == 0) return Error.NotFound();
                await Entry(c, "dropped");
                break;
            default:
                if (f.Entry != "dropped" || f.State != "dropped") return Error.Conflict("ai.week_state", "The item is not archived.");
                await c.Tx.ExecAsync("update item set state = 'open', version = version + 1, updated_at = now() where id = $1", c.Ct, f.Item);
                await Entry(c, "open");
                break;
        }
        return new None();
    }

    private static ValueTask<int> Entry(Call<WeekActInput> c, string state) => c.Tx.ExecAsync("update ai_week_entry set state = $2 where id = $1", c.Ct, c.In.Entry, state);
}

/// <summary>Remembers that the person's automatic ask (an area and a size after a save, <c>?auto=1</c>) was made for an item. True the first time, false after: a reload or a typed address never calls the AI again. An item the person does not see is not found.</summary>
[NoTool("the page's own bookkeeping for the automatic ask")]
public sealed class NoteAutoFill : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<bool>> Run(Call<Guid> c)
    {
        var seen = await c.Tx.QueryAsync($"select i.id from item i where {Visible.Item} and i.parent_id is null and i.id = $2", r => r.GetGuid(0), c.Ct, c.UserId, c.In);
        if (seen.Count == 0) return Error.NotFound();
        return await c.Tx.ExecAsync("insert into ai_fill_asked (item_id, user_id) values ($2, $1) on conflict do nothing", c.Ct, c.UserId, c.In) == 1;
    }
}
