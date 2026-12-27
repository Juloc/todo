using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Id">A top item the person sees.</param>
/// <param name="On">True: important (priority 1, "first"); false: normal again.</param>
public sealed record ImportantInput(Guid Id, bool On);

/// <summary>The star of a row: it sets the priority the edit has (1 first, 2 normal), with the permission of the edit and the one visibility rule. Another person's private item is 404.</summary>
[NoTool("an AI changes the priority with update_item, which keeps the whole item and has an undo")]
public sealed class SetImportant : ToolWrite<ImportantInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<None>> Write(Call<ImportantInput> c)
    {
        var found = await c.Tx.QueryAsync($"select i.priority::int from item i where {Visible.Item} and i.parent_id is null and i.id = $2 for update", r => r.GetInt32(0), c.Ct, c.UserId, c.In.Id);
        if (found.Count == 0) return Error.NotFound();
        if ((found[0] == 1) != c.In.On) await c.Tx.ExecAsync("update item set priority = $2, version = version + 1, updated_at = now() where id = $1", c.Ct, c.In.Id, (short)(c.In.On ? 1 : 2));
        return new None();
    }
}

/// <summary>The symbol and colour of one area (the colour null: none).</summary>
public sealed record AreaLook(Guid Id, string Icon, int? Color, bool Resting = false);

public sealed record AreaLooksInput(AreaLook[] Looks);

/// <summary>Sets symbol and colour of several areas at once (the taken-over proposal, and its Undo). Every area must be one the person may use, every symbol an allowed one; else nothing changes.</summary>
[NoTool("a person takes a proposal over on the page; a tool changes one area with save_area")]
public sealed class SaveAreaLooks : ToolWrite<AreaLooksInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "areas.write") { GoesOut = false };

    protected override Error? Validate(AreaLooksInput input)
    {
        var v = new Validator();
        if (input.Looks.Length is < 1 or > 200 || input.Looks.Any(l => Array.IndexOf(SaveArea.Icons, l.Icon) < 0 || l.Color is < 0 or > 9)) v.Fail("looks", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Write(Call<AreaLooksInput> c)
    {
        foreach (var l in c.In.Looks)
            if (await c.Tx.ExecAsync($"update area a set icon = $3, color = $4, resting = $5 where {Visible.Area} and a.id = $2", c.Ct, c.UserId, l.Id, l.Icon, (short?)l.Color, l.Resting) != 1) return Error.NotFound();
        return new None();
    }
}

public sealed record ArchiveInput(Guid Id, bool Archived);

/// <summary>"Ablegen" of the task's window: the item is archived, not deleted (state "dropped"), and the Undo brings it back. Only who may remove it (never one that is only shared).</summary>
[NoTool("a person puts a task away on its window")]
public sealed class SetArchived : ToolWrite<ArchiveInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<None>> Write(Call<ArchiveInput> c) =>
        await c.Tx.ExecAsync($"update item i set state = $3, version = version + 1, updated_at = now() where i.id = $2 and i.parent_id is null and i.state = $4 and {Visible.Item} and {Visible.ItemRemovable}",
            c.Ct, c.UserId, c.In.Id, c.In.Archived ? "dropped" : "open", c.In.Archived ? "open" : "dropped") == 1 ? new None() : Error.NotFound();
}
