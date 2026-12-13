using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Parent">The checklist or the project the line belongs to.</param>
public sealed record LineInput(Guid Parent, string Title)
{
    public Error? Check()
    {
        var v = new Validator();
        v.Text("title", Title, 200);
        return v.Error;
    }
}

/// <summary>
/// Adds a line to a checklist or a step to the end of a project (docs/ARCHITECTURE.md, sections 3 and 6). The parent is found through the visibility condition (another person's private item is 404;
/// a person it is shared with may add) and locked; it must hold a checklist or a project (else <c>holds</c> is invalid). The child gets the parent's owner and no area, so Google never sends it.
/// At most <see cref="ReadItem.LineCap"/> children. A new step reopens a project that was done.
/// </summary>
[NoTool("the page's line field; a tool adds whole items with add_item")]
public sealed class AddLine : Service<LineInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(LineInput input) => input.Check();

    protected override async ValueTask<Result<Guid>> Run(Call<LineInput> c) => await Lines.AddAsync(c.Tx, c.UserId, c.In.Parent, c.In.Title, null, c.Ct);
}

/// <summary>The one insert of a line or a step (the page's field and the steps the AI proposed and the person took over come here).</summary>
internal static class Lines
{
    /// <summary>Adds a line or a step at the end of a checklist or project the person sees (404 otherwise): the checks of <see cref="AddLine"/>. <paramref name="minutes"/> is the size of a step, or null.</summary>
    public static async ValueTask<Result<Guid>> AddAsync(SqlTx tx, Guid user, Guid parent, string title, int? minutes, CancellationToken ct)
    {
        var held = await tx.QueryAsync($"select i.holds, (select count(*)::int from item k where k.parent_id = i.id and k.deleted_at is null) from item i where {Visible.Item} and i.parent_id is null and i.id = $2 for update",
            r => (Holds: r.IsDBNull(0) ? null : r.GetString(0), Count: r.GetInt32(1)), ct, user, parent);
        if (held.Count == 0) return Error.NotFound();
        if (held[0].Holds is null) return new Error(ErrorKind.Invalid, "invalid", "The item holds no lines.", new Dictionary<string, string> { ["holds"] = Validator.NotValid });
        if (held[0].Count >= ReadItem.LineCap) return new Error(ErrorKind.Invalid, "invalid", "The item holds as many lines as it may.", new Dictionary<string, string> { ["title"] = Validator.OutOfRange });
        var made = Ids.New();
        // F30: lines made without a position (the form's, a seed) stand in their read order (position, title); give them one first, so the new line is numbered after them and lands at the END
        await tx.ExecAsync("""
            update item k set position = n.rn from (select s.id, row_number() over (order by s.position nulls last, lower(s.title), s.id) as rn from item s where s.parent_id = $1 and s.deleted_at is null) n
            where k.id = n.id and k.parent_id = $1 and k.position is distinct from n.rn
            """, ct, parent);
        await tx.ExecAsync("""
            insert into item (id, owner_id, parent_id, title, position, created_by, minutes)
            select $1, p.owner_id, p.id, $3, coalesce((select max(k.position) from item k where k.parent_id = p.id and k.deleted_at is null), 0) + 1, $4, $5 from item p where p.id = $2
            """, ct, made, parent, title.Trim(), user, (short?)minutes);
        await Items.ProjectChangedAsync(tx, made, ct, added: true);
        return made;
    }
}

/// <param name="Line">The line of a checklist.</param>
/// <param name="Done">The state it gets: ticked or open.</param>
public sealed record TickLineInput(Guid Line, bool Done);

/// <summary>
/// Ticks a line of a checklist, or opens it again: its state, never a completion (the history is the parent's; docs/DECISIONS.md, 2026-12-04). The same call twice does the same. A step of a project is not
/// a line: it is ticked like any item and has its own completions (invalid here). Another person's private item is 404.
/// </summary>
[NoTool("a tick of a line belongs to the item's page")]
public sealed class TickLine : Service<TickLineInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<None>> Run(Call<TickLineInput> c)
    {
        var found = await c.Tx.QueryAsync($"select p.holds from item i join item p on p.id = i.parent_id where {Visible.Item} and i.id = $2 for update of i", r => r.IsDBNull(0) ? "" : r.GetString(0), c.Ct, c.UserId, c.In.Line);
        if (found.Count == 0) return Error.NotFound();
        if (found[0] != "checklist") return new Error(ErrorKind.Invalid, "invalid", "Only a line of a checklist is ticked here.", new Dictionary<string, string> { ["line"] = Validator.NotValid });
        await c.Tx.ExecAsync("update item set state = $2, updated_at = now() where id = $1 and state <> $2", c.Ct, c.In.Line, c.In.Done ? "done" : "open");
        return new None();
    }
}

/// <summary>
/// Deletes a line or a step. A step of a project goes to the bin with Undo like an item (decision 484, choice (1) of 13 Dec; the result is true: the page's toast offers Undo); a line of a checklist is removed (false). Any person who
/// sees the parent may. Another person's private item is 404. A project is done or open again by what is left.
/// </summary>
[NoTool("the page's delete of a line")]
public sealed class DeleteLine(TimeProvider time) : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<bool>> Run(Call<Guid> c)
    {
        var rows = await c.Tx.QueryAsync($"select i.parent_id, p.holds, i.owner_key from item i join item p on p.id = i.parent_id where {Visible.Item} and i.parent_id is not null and i.id = $2", r => (Parent: r.GetGuid(0), Holds: r.IsDBNull(1) ? "" : r.GetString(1), Key: r.GetGuid(2)), c.Ct, c.UserId, c.In);
        if (rows.Count == 0) return Error.NotFound();
        var (parent, holds, key) = rows[0];
        // the parent first, then the step: the order of AddLine and MoveStep (two people in one project must not deadlock)
        await c.Tx.ExecAsync("select 1 from item where id = $1 for update", c.Ct, parent);
        await c.Tx.ExecAsync("select 1 from item where id = $1 for update", c.Ct, c.In);
        var binned = holds == "project";
        // a step carries its parent's owner key, and whoever sees the parent may delete it (so the key is the step's own, after the visibility check)
        if (binned) { if (!await Bin.DeleteAsync(c.Tx, "item", c.In, "owner_key", [key], Items.Moment(time), c.Ct)) return Error.NotFound(); }
        else await c.Tx.ExecAsync("delete from item where id = $1", c.Ct, c.In);
        // the project is looked at through a sibling: one that is left stands for the others
        var left = await c.Tx.QueryAsync("select id from item where parent_id = $1 and deleted_at is null limit 1", r => r.GetGuid(0), c.Ct, parent);
        if (left.Count > 0) await Items.ProjectChangedAsync(c.Tx, left[0], c.Ct);
        return binned;
    }
}

/// <param name="Line">The step to move.</param>
/// <param name="Dir">-1 one place up (earlier), 1 one place down.</param>
public sealed record MoveStepInput(Guid Line, int Dir);

/// <summary>Moves a step of a project one place up or down: the positions of the project's steps are written again 1, 2, 3 … in the new order. A line of a checklist has no order (invalid). Another person's private item is 404.</summary>
[NoTool("the page's arrows beside a step")]
public sealed class MoveStep : Service<MoveStepInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(MoveStepInput input)
    {
        var v = new Validator();
        if (input.Dir is not (-1 or 1)) v.Fail("dir", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<MoveStepInput> c)
    {
        var found = await c.Tx.QueryAsync($"select p.id, p.holds from item i join item p on p.id = i.parent_id where {Visible.Item} and i.id = $2", r => (Parent: r.GetGuid(0), Holds: r.IsDBNull(1) ? "" : r.GetString(1)), c.Ct, c.UserId, c.In.Line);
        if (found.Count == 0) return Error.NotFound();
        if (found[0].Holds != "project") return new Error(ErrorKind.Invalid, "invalid", "Only the steps of a project have an order.", new Dictionary<string, string> { ["line"] = Validator.NotValid });
        var parent = found[0].Parent;
        await c.Tx.ExecAsync("select 1 from item where id = $1 for update", c.Ct, parent);
        var ids = await c.Tx.QueryAsync("select id from item where parent_id = $1 and deleted_at is null order by position nulls last, lower(title), id", r => r.GetGuid(0), c.Ct, parent);
        var at = ids.IndexOf(c.In.Line);
        var to = at + c.In.Dir;
        if (at < 0 || to < 0 || to >= ids.Count) return new None();              // already first or last: nothing to do
        (ids[at], ids[to]) = (ids[to], ids[at]);
        var places = new int[ids.Count];
        for (var k = 0; k < places.Length; k++) places[k] = k + 1;
        await c.Tx.ExecAsync("update item i set position = x.pos, updated_at = now() from unnest($1::uuid[], $2::int[]) as x(id, pos) where i.id = x.id and i.position is distinct from x.pos", c.Ct, ids.ToArray(), places);
        return new None();
    }
}

/// <summary>What the capture field posts: one line (docs/DECISIONS.md, 2026-12-04; <see cref="Capture"/>).</summary>
public sealed record CaptureInput(string Text);

/// <summary>
/// Makes an item from one line of quick capture: <see cref="Capture.Parse"/> reads <c>#area</c> (an area the person may use), <c>@label</c> (labels the person may use), <c>+person</c> (or the old <c>@person</c>: the item is then the household's and given to that person),
/// <c>!1</c> to <c>!3</c> (the priority) and a day word, a time of day and a repeat (a repeat makes a chore); the rest is the title. Without <c>@</c> the item is private to the writer, as an item an agent makes. Returns the new item's id.
/// </summary>
[NoTool("the capture field of Today and All; a tool makes an item with add_item")]
public sealed class CaptureItem(Zones zones, TimeProvider time) : Service<CaptureInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(CaptureInput input)
    {
        var v = new Validator();
        v.Text("text", input.Text, 400);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<CaptureInput> c)
    {
        var areas = await c.Tx.QueryAsync($"select a.id, a.name, a.owner_id is null from area a where {Visible.Area} order by a.id", r => new CaptureArea(r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), c.Ct, c.UserId);
        var people = await c.Tx.QueryAsync($"select u.id, u.name from users u where {Family.Person} order by u.id", r => new CapturePerson(r.GetGuid(0), r.GetString(1)), c.Ct);
        var labels = await c.Tx.QueryAsync($"select l.id, l.name from label l where {Visible.Label} order by l.id", r => new CaptureLabel(r.GetGuid(0), r.GetString(1)), c.Ct, c.UserId);
        var got = Capture.Parse(c.In.Text, Days.Today(zones, c.Caller, time), areas, people, labels);
        var rep = got.Repeat;
        // a repeat makes the item a chore (its first day is the day named, else today); else a task due on the day named
        var item = new ItemInput(null, 0, got.Title, "", got.PersonId is not null, got.AreaId, rep?.Comes ?? "once", rep?.N, rep?.Unit, rep?.Days ?? 0, rep is null ? null : got.Day, rep is null ? got.Day : null, null,
            got.PersonId is { } who ? new ItemWho(null, who, []) : null, Priority: got.Priority ?? 2, DueTime: got.Time);
        if (item.Check() is { } wrong) return wrong;
        var made = await Items.CreateAsync(c, item, zones, time);
        if (made.Ok && got.LabelIds is { Length: > 0 } ids && await Labels.SetAsync(c.Tx, c.UserId, made.Value, ids, c.Ct) is { } problem) return problem;
        return made;
    }
}

/// <summary>The words a capture line may name, for the quick-add sheet's highlighting (the same sets <see cref="CaptureItem"/> reads, see <see cref="ReadRowExtras"/>): the areas, the people and the labels the person may use.</summary>
public sealed record CaptureWords(CaptureArea[] Areas, CapturePerson[] People, CaptureLabel[] Labels)
{
    public static readonly CaptureWords None = new([], [], []);
}
