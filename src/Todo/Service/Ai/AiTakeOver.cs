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
