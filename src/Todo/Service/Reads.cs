using Base.Core;
using Base.Service;
using Npgsql;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>How an open item is read for Today and the list: its fields, its area, and the newest day done and day settled of its history (one lateral aggregate).</summary>
internal static class ItemSql
{
    /// <summary>The columns of <see cref="Read"/>, for an item of the alias <c>i</c> with its area <c>a</c> (left join) and its history <c>h</c> (lateral).</summary>
    public const string Columns = """
        i.id, i.title, i.owner_id is null, a.name, a.icon, i.rule_kind, i.rule_n, i.rule_unit, i.rule_days, i.starts_on, i.due_on, i.minutes, i.state, i.paused, i.version,
        h.last_done, h.last_due
        """;

    /// <summary>The joins of <see cref="Columns"/>.</summary>
    public const string Joins = """
        left join area a on a.id = i.area_id
        left join lateral (select max(k.done_on) as last_done, max(k.due_on) as last_due from completion k where k.item_id = i.id) h on true
        """;

    public static ItemRow Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
        r.IsDBNull(5) ? null : new Rule(r.GetString(5), r.GetInt16(6), r.GetString(7), r.IsDBNull(8) ? 0 : r.GetInt16(8)),
        r.IsDBNull(9) ? null : r.GetFieldValue<DateOnly>(9), r.IsDBNull(10) ? null : r.GetFieldValue<DateOnly>(10), r.IsDBNull(11) ? null : r.GetInt16(11),
        r.GetString(12), r.GetBoolean(13), r.GetInt32(14),
        r.IsDBNull(15) ? null : r.GetFieldValue<DateOnly>(15), r.IsDBNull(16) ? null : r.GetFieldValue<DateOnly>(16));

    /// <summary>A completion with its item's title and the name of who did it (null when that account is gone). Columns of <c>k</c>, <c>i</c> and <c>u</c>.</summary>
    public const string CompletionColumns = "k.id, k.item_id, i.title, k.done_on, k.done_at, k.due_on, k.done_by, u.name, k.source";

    public static CompletionRow ReadCompletion(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetFieldValue<DateTimeOffset>(4),
        r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8));
}

/// <param name="Day">The day shown (<c>?day=</c>), or null for today.</param>
public sealed record TodayQuery(DateOnly? Day);

/// <summary>
/// Today (docs/ARCHITECTURE.md, section 6): ONE batch of two statements, (a) every open visible item with its area and the newest day done and settled, (b) the completions
/// of the strip's seven days; <see cref="TodayPlan"/> computes the strip and the rows of the day in memory. "Today" is the caller's day in base's zone, never the server clock.
/// The open items are read up to <see cref="Cap"/> (a household has tens; the 10 000 rows of the budget test show what a cap costs).
/// </summary>
[Tool(Main = true)]
public sealed class ReadToday(Zones zones, TimeProvider time) : Service<TodayQuery, TodayView>
{
    public const int Cap = 2000;

    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<TodayView>> Run(Call<TodayQuery> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var day = c.In.Day is { } d && Math.Abs(d.DayNumber - today.DayNumber) <= 366 ? d : today;
        var monday = ItemStats.Monday(day);
        var batch = c.Sql.Batch();
        var open = batch.Add($"""
            select {ItemSql.Columns} from item i {ItemSql.Joins}
            where {Visible.Item} and i.parent_id is null and i.state = 'open' and not i.paused and (i.rule_kind is not null or i.due_on <= $2)
            order by i.id limit $3
            """, ItemSql.Read, c.UserId, monday.AddDays(6), Cap + 1);
        var done = batch.Add($"""
            select {ItemSql.CompletionColumns} from completion k join item i on i.id = k.item_id left join users u on u.id = k.done_by
            where {Visible.Item} and k.done_on between $2 and $3 order by k.done_at
            """, ItemSql.ReadCompletion, c.UserId, monday, monday.AddDays(6));
        await batch.RunAsync(c.Ct);
        var items = open.Items;
        var capped = items.Count > Cap;
        if (capped) items.RemoveAt(items.Count - 1);
        return TodayPlan.Plan(items, done.Items, today, day, capped);
    }
}

/// <param name="After">The cursor (the lower-case title and the id of the last row), or null for the first page.</param>
/// <param name="Area">Only items of this area, or null.</param>
/// <param name="Kind">"chores", "tasks", or null for both.</param>
public sealed record ItemsQuery(string? After = null, int Limit = 50, Guid? Area = null, string? Kind = null);

public sealed record ItemList(Page<ItemRow> Items, DateOnly Today);

/// <summary>Every visible open item by title, one bounded page by cursor (LIST-01), with the area and history that the next due day needs. One statement, no count.</summary>
[Tool(Main = true)]
public sealed class ListItems(Zones zones, TimeProvider time) : Service<ItemsQuery, ItemList>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<ItemList>> Run(Call<ItemsQuery> c)
    {
        string? afterTitle = null; Guid? afterId = null;
        if (Cursor.TryDecode(c.In.After, 2, out var parts) && Guid.TryParse(parts[1], out var id)) { afterTitle = parts[0]; afterId = id; }
        var kind = c.In.Kind is "chores" or "tasks" ? c.In.Kind : null;
        var rows = await c.Sql.QueryAsync($"""
            select {ItemSql.Columns} from item i {ItemSql.Joins}
            where {Visible.Item} and i.parent_id is null and i.state = 'open'
              and ($2::uuid is null or i.area_id = $2)
              and ($3::text is null or ($3 = 'chores') = (i.rule_kind is not null))
              and ($4::text is null or (lower(i.title), i.id) > ($4, $5::uuid))
            order by lower(i.title), i.id limit $6
            """, ItemSql.Read, c.Ct, c.UserId, c.In.Area, kind, afterTitle, afterId, c.In.Limit + 1);
        return new ItemList(Page<ItemRow>.From(rows, c.In.Limit, r => Cursor.Encode(r.Title.ToLowerInvariant(), r.Id.ToString("N"))), Days.Today(zones, c.Caller, time));
    }
}

/// <summary>
/// One item with its numbers (docs/ARCHITECTURE.md, section 6): ONE batch of three statements, the item (visible, with its area and history), its completions of the last
/// year and a week (the 52 squares, the last 30 days and the newest 20), and the newest eleven days done of three years (the usual gap). Another person's private item is 404.
/// </summary>
[Tool(Main = true)]
public sealed class ReadItem(Zones zones, TimeProvider time) : Service<Guid, ItemView>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    private sealed record Head(ItemRow Item, string Note, Guid? AreaId, bool Mine, int Total);

    protected override async ValueTask<Result<ItemView>> Run(Call<Guid> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var yearStart = ItemStats.Monday(today).AddDays(-7 * (ItemStats.Weeks - 1));
        var batch = c.Sql.Batch();
        var head = batch.Add($"""
            select {ItemSql.Columns}, i.note, i.area_id, i.owner_id = $1, (select count(*)::int from completion k where k.item_id = i.id)
            from item i {ItemSql.Joins} where {Visible.Item} and i.id = $2
            """, r => new Head(ItemSql.Read(r), r.GetString(17), r.IsDBNull(18) ? null : r.GetGuid(18), !r.IsDBNull(19) && r.GetBoolean(19), r.GetInt32(20)), c.UserId, c.In);
        var year = batch.Add($"""
            select {ItemSql.CompletionColumns} from completion k join item i on i.id = k.item_id left join users u on u.id = k.done_by
            where {Visible.Item} and k.item_id = $2 and k.done_on >= $3 order by k.done_on desc, k.done_at desc limit 2000
            """, ItemSql.ReadCompletion, c.UserId, c.In, yearStart);
        var gaps = batch.Add($"""
            select distinct k.done_on from completion k join item i on i.id = k.item_id
            where {Visible.Item} and k.item_id = $2 and k.done_on > $3 order by k.done_on desc limit {ItemStats.GapCount + 1}
            """, r => r.GetFieldValue<DateOnly>(0), c.UserId, c.In, today.AddDays(-365 * ItemStats.GapYears));
        await batch.RunAsync(c.Ct);
        if (head.Items.Count == 0) return Error.NotFound();
        var h = head.Items[0];
        var done = year.Items;
        var due = TodayPlan.Due(h.Item);
        var (weeks, legend) = ItemStats.Year(done.ConvertAll(k => (k.DoneOn, k.DoneBy, k.DoneByName)), today);
        var last = done.Count > 0 ? done[0] : null;
        return new ItemView(h.Item, h.Note, h.AreaId, today, h.Item.State == "open" ? due : null, due is { } d && d < today && h.Item.State == "open" ? today.DayNumber - d.DayNumber : 0,
            last, ItemStats.UsualGap(gaps.Items, today), ItemStats.CountIn(done.ConvertAll(k => k.DoneOn), today, 30), h.Total, weeks, legend,
            done.Count > 20 ? done.GetRange(0, 20).ToArray() : done.ToArray(), h.Mine);
    }
}

/// <summary>The areas the person may use: the household's and their own, by name.</summary>
[Tool(Main = true)]
public sealed class ListAreas : Service<None, AreaRow[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<AreaRow[]>> Run(Call<None> c) =>
        (await c.Sql.QueryAsync($"""
            select a.id, a.name, a.icon, a.owner_id is null, (select count(*)::int from item i where i.area_id = a.id and {Visible.Item})
            from area a where {Visible.Area} order by a.owner_id is not null, lower(a.name), a.id
            """, r => new AreaRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4)), c.Ct, c.UserId)).ToArray();
}
