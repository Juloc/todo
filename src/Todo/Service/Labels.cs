using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>The labels the person may use: the household's and their own, by name, with how many visible items carry each (docs/ARCHITECTURE.md, sections 3 and 6).</summary>
[Tool]
public sealed class ListLabels : Service<None, LabelRow[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<LabelRow[]>> Run(Call<None> c) =>
        (await c.Sql.QueryAsync(Labels.ListSql, Labels.ReadLabel, c.Ct, c.UserId)).ToArray();
}

/// <summary>The labels of some items, for a page of rows in ONE call: only items the reader sees and only labels the reader may use (a private label of another person never comes back, even on a shared item).</summary>
[NoTool("a page reads the labels of its rows")]
public sealed class ReadItemLabels : Service<Guid[], ItemLabel[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<ItemLabel[]>> Run(Call<Guid[]> c) =>
        c.In.Length == 0 ? Array.Empty<ItemLabel>() :
        (await c.Sql.QueryAsync(Labels.OfItems, r => new ItemLabel(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)), c.Ct, c.UserId, c.In)).ToArray();
}

/// <param name="Ids">The rows a page shows: their labels come back (none asked: none read).</param>
/// <param name="List">Also the labels the person may use, with their item counts (the filter chips of Alle).</param>
/// <param name="Words">Also the words a capture line may name (the quick-add sheet of a phone).</param>
public sealed record RowExtrasQuery(Guid[] Ids, bool List = false, bool Words = false);

/// <summary>What a list page needs besides its rows, in one trip: <see cref="Labels"/> of the rows, the <see cref="List"/> of usable labels, the capture <see cref="Words"/>.</summary>
public sealed record RowExtras(ItemLabel[] Labels, LabelRow[] List, CaptureWords Words, ItemSlot[]? Slots = null)
{
    public static readonly RowExtras None = new([], [], CaptureWords.None);
}

/// <summary>The slot of one row's item, for the reader alone (<see cref="RowExtras.Slots"/>).</summary>
public sealed record ItemSlot(Guid ItemId, SlotSpan Span);

/// <summary>
/// The labels of a page's rows, and when asked the usable labels and the capture words, as ONE call (PERF: the list pages keep three calls). The same statements and the same visibility as <see cref="ReadItemLabels"/>,
/// <see cref="ListLabels"/> and the capture itself: another person's private label, area or private item never comes back.
/// </summary>
[NoTool("a list page reads what its rows and its sheet need")]
public sealed class ReadRowExtras : Service<RowExtrasQuery, RowExtras>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<RowExtras>> Run(Call<RowExtrasQuery> c)
    {
        var batch = c.Sql.Batch();
        var labels = c.In.Ids.Length > 0 ? batch.Add(Labels.OfItems, r => new ItemLabel(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)), c.UserId, c.In.Ids) : null;
        var slots = c.In.Ids.Length > 0 ? batch.Add("select distinct on (s.item_id) s.item_id, s.start_at, s.end_at from plan_slot s where s.user_id = $1 and s.item_id = any($2) order by s.item_id, s.start_at",
            r => new ItemSlot(r.GetGuid(0), new SlotSpan(r.GetFieldValue<DateTimeOffset>(1), r.GetFieldValue<DateTimeOffset>(2))), c.UserId, c.In.Ids) : null;
        var list = c.In.List ? batch.Add(Labels.ListSql, Labels.ReadLabel, c.UserId) : null;
        var areas = c.In.Words ? batch.Add($"select a.id, a.name, a.owner_id is null from area a where {Visible.Area} order by a.id", r => new CaptureArea(r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), c.UserId) : null;
        var people = c.In.Words ? batch.Add($"select u.id, u.name from users u where {Family.Person} order by u.id", r => new CapturePerson(r.GetGuid(0), r.GetString(1))) : null;
        var names = c.In.Words ? batch.Add($"select l.id, l.name from label l where {Visible.Label} order by l.id", r => new CaptureLabel(r.GetGuid(0), r.GetString(1)), c.UserId) : null;
        await batch.RunAsync(c.Ct);
        return new RowExtras(labels?.Items.ToArray() ?? [], list?.Items.ToArray() ?? [],
            areas is null ? CaptureWords.None : new CaptureWords(areas.Items.ToArray(), people!.Items.ToArray(), names!.Items.ToArray()), slots?.Items.ToArray());
    }
}

public sealed record LabelInput(Guid? Id, string Name, int Colour, bool Household);

/// <summary>
/// Makes, renames or recolours a label: the household's (any person with <c>areas.write</c>, as for areas) or the person's own. A name is unique per owner without regard to case. A change keeps whose the label is;
/// another person's private label is "not found". A name is one word or several, never starting with a mark of the capture line (<c>@ + # !</c>), so a capture line can say it.
/// </summary>
[Tool]
public sealed class SaveLabel : ToolWrite<LabelInput, Guid>
{
    public const int NameMax = 40, Colours = 10;

    public override ServiceInfo Info => new(Op.Write, "areas.write") { GoesOut = false };

    protected override Error? Validate(LabelInput input)
    {
        var v = new Validator();
        v.Text("name", input.Name, NameMax);
        if (input.Colour is < 0 or >= Colours) v.Fail("colour", Validator.OutOfRange);
        if (input.Name?.TrimStart() is { Length: > 0 } n && "@+#!".Contains(n[0])) v.Fail("name", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Write(Call<LabelInput> c)
    {
        var name = c.In.Name.Trim();
        if (c.In.Id is not { } id)
        {
            object? owner = c.In.Household ? null : c.UserId;
            return await MakeAsync(c.Tx, owner, name, c.In.Colour, c.Ct);
        }
        var found = await c.Tx.QueryAsync($"select l.owner_id from label l where {Visible.Label} and l.id = $2 for update", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), c.Ct, c.UserId, id);
        if (found.Count == 0) return Error.NotFound();
        if (await TakenAsync(c.Tx, found[0], name, id, c.Ct)) return Taken();
        await c.Tx.ExecAsync("update label set name = $2, colour = $3 where id = $1", c.Ct, id, name, (short)c.In.Colour);
        return id;
    }

    /// <summary>A new label (also the task's window): a name is unique per owner.</summary>
    internal static async ValueTask<Result<Guid>> MakeAsync(SqlTx tx, object? owner, string name, int colour, CancellationToken ct)
    {
        if (await TakenAsync(tx, owner, name, null, ct)) return Taken();
        var made = Ids.New();
        await tx.ExecAsync("insert into label (id, owner_id, name, colour) values ($1, $2, $3, $4)", ct, made, owner, name, (short)colour);
        return made;
    }

    private static async ValueTask<bool> TakenAsync(SqlTx tx, object? owner, string name, Guid? except, CancellationToken ct) =>
        (await tx.QueryAsync("""
            select 1 from label where coalesce(owner_id, '00000000-0000-0000-0000-000000000000') = coalesce($1::uuid, '00000000-0000-0000-0000-000000000000') and lower(name) = lower($2) and id <> coalesce($3::uuid, '00000000-0000-0000-0000-000000000000')
            """, r => r.GetInt32(0), ct, owner, name, except)).Count > 0;

    private static Error Taken() => new(ErrorKind.Invalid, "invalid", "That name is taken.", new Dictionary<string, string> { ["name"] = "taken" });
}

/// <summary>Deletes a label (the household's, or one's own); the items stay, without it.</summary>
[Tool]
public sealed class DeleteLabel : ToolWrite<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "areas.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Write(Call<Guid> c) =>
        await c.Tx.ExecAsync($"delete from label l where {Visible.Label} and l.id = $2", c.Ct, c.UserId, c.In) == 1 ? new None() : Error.NotFound();
}

/// <summary>The labels of one item: the whole set the caller means. Only labels the caller may use count, on both sides (see <see cref="Labels.SetAsync"/>).</summary>
public sealed record ItemLabelsInput(Guid Item, Guid[] Labels);

/// <summary>Sets the labels of an item the person sees (a shared private item too). Another person's private label on it stays as it is and is never shown; a label the caller may not use is invalid.</summary>
[Tool]
public sealed class SetItemLabels : ToolWrite<ItemLabelsInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<None>> Write(Call<ItemLabelsInput> c) =>
        await Labels.SetAsync(c.Tx, c.UserId, c.In.Item, c.In.Labels, c.Ct) is { } problem ? problem : new None();
}

/// <summary>The labels a new item is to carry, checked before the item is saved (review itempages-5).</summary>
public sealed record LabelsCheckInput(Guid[] Labels);

/// <summary>Checks labels for a new item before it is saved, by the same rule <see cref="SetItemLabels"/> applies: at most <see cref="Labels.PerItem"/>, each one the person may use. Writes nothing.</summary>
[NoTool("the item form checks its labels before it saves the item")]
public sealed class CheckItemLabels : Service<LabelsCheckInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<None>> Run(Call<LabelsCheckInput> c) =>
        await Labels.CheckAsync(c.Tx, c.UserId, c.In.Labels, c.Ct) is { } problem ? problem : new None();
}

/// <summary>The write rule of an item's labels (SVC-01: logic takes the transaction).</summary>
internal static class Labels
{
    public const int PerItem = 20;

    /// <summary>The statement of <see cref="ListLabels"/> ($1 the person): the labels the person may use with the number of visible items that carry each.</summary>
    public static readonly string ListSql = $"""
        select l.id, l.name, l.colour::int, l.owner_id is null, (select count(*)::int from item_label il join item i on i.id = il.item_id where il.label_id = l.id and {Visible.Item})
        from label l where {Visible.Label} order by l.owner_id is not null, lower(l.name), l.id
        """;

    public static LabelRow ReadLabel(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetBoolean(3), r.GetInt32(4));

    /// <summary>The statement of <see cref="ReadItemLabels"/> ($1 the person, $2 the item ids): only items the person sees, only labels the person may use.</summary>
    public static readonly string OfItems = $"""
        select il.item_id, l.id, l.name, l.colour::int, l.owner_id is null
        from item_label il join item i on i.id = il.item_id join label l on l.id = il.label_id
        where il.item_id = any($2) and {Visible.Item} and {Visible.Label} order by il.item_id, lower(l.name), l.id
        """;

    /// <summary>
    /// Makes <paramref name="labels"/> the labels of the item the person sees. Null: written; else the error (not found for an item that is not theirs to see; invalid for a label they may not use or too many).
    /// Only labels the person may use are removed, so a shared item's labels of another person stay.
    /// </summary>
    public static async ValueTask<Error?> SetAsync(SqlTx tx, Guid user, Guid item, Guid[] labels, CancellationToken ct)
    {
        var want = labels.Distinct().ToArray();
        if (want.Length > PerItem) return Bad();
        var visible = await tx.QueryAsync($"select 1 from item i where {Visible.Item} and i.id = $2", r => r.GetInt32(0), ct, user, item);
        if (visible.Count == 0) return Error.NotFound();
        if (await CheckAsync(tx, user, want, ct) is { } bad) return bad;
        await tx.ExecAsync($"delete from item_label il using label l where il.item_id = $2 and l.id = il.label_id and {Visible.Label} and not (l.id = any($3))", ct, user, item, want);
        await tx.ExecAsync("insert into item_label (item_id, label_id) select $1, x from unnest($2::uuid[]) x on conflict do nothing", ct, item, want);
        return null;
    }

    /// <summary>Null when the person may put exactly these labels on an item: at most <see cref="PerItem"/>, and every one a label the person may use. Writes nothing.</summary>
    public static async ValueTask<Error?> CheckAsync(SqlTx tx, Guid user, Guid[] labels, CancellationToken ct)
    {
        var want = labels.Distinct().ToArray();
        if (want.Length > PerItem) return Bad();
        if (want.Length > 0)
        {
            var usable = await tx.QueryAsync($"select count(*)::int from label l where {Visible.Label} and l.id = any($2)", r => r.GetInt32(0), ct, user, want);
            if (usable[0] != want.Length) return Bad();
        }
        return null;
    }

    private static Error Bad() => new(ErrorKind.Invalid, "invalid", "A label is not one this item may use.", new Dictionary<string, string> { ["labels"] = "invalid" });
}
