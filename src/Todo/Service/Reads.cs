using Base.Core;
using Base.Data;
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
        h.last_done, h.last_due, au.id, au.name, exists (select 1 from item_rotation r where r.item_id = i.id), i.holds, i.due_time, i.priority
        """;

    /// <summary>How many columns <see cref="Columns"/> has: a statement that reads more columns after them starts at this index.</summary>
    public const int Width = 23;

    /// <summary>The joins of <see cref="Columns"/>, for the code that reads an item by its id without a caller (the Google sync, the lock of a tick): the area as it is.</summary>
    public const string Joins = """
        left join area a on a.id = i.area_id
        left join users au on au.id = i.assignee_id and au.state = 'active' and au.hub_ended_at is null and au.roles && array['admin', 'member']::text[]
        left join lateral (select max(k.done_on) filter (where k.source <> 'series') as last_done, max(k.due_on) as last_due from completion k where k.item_id = i.id) h on true
        """;

    /// <summary>
    /// The joins of <see cref="Columns"/> for a read by a person (<c>$1</c> is the caller): the area shows only when it is the household's or the caller's own, so a person an item is shared with never
    /// sees the owner's private area name or icon (docs/DECISIONS.md). An assignee who is not a person of the household (see <c>Family.Person</c>) is nobody.
    /// </summary>
    public const string CallerJoins = """
        left join area a on a.id = i.area_id and (a.owner_id is null or a.owner_id = $1)
        left join users au on au.id = i.assignee_id and au.state = 'active' and au.hub_ended_at is null and au.roles && array['admin', 'member']::text[]
        left join lateral (select max(k.done_on) filter (where k.source <> 'series') as last_done, max(k.due_on) as last_due from completion k where k.item_id = i.id) h on true
        """;

    /// <summary>The Eingang (inbox): open items of the top level without a day, a rule, an area or a pause (docs/PLAN-daily-use.md, "Small decisions"); the condition for an item of the alias <c>i</c>. <see cref="Inbox.Matches"/> is the same rule in memory.</summary>
    /// <summary>
    /// The item of this alias is not in a resting area. A resting area's tasks stay, but stand in no list, no number, no reminder and no proposal; a search and the area itself still show them.
    /// Every statement that lists or counts open items names it (a step by its project's alias).
    /// </summary>
    public static string Awake(string alias = "i") => $"not exists (select 1 from area ra where ra.id = {alias}.area_id and ra.resting)";

    public const string InboxWhere = "i.parent_id is null and i.state = 'open' and not i.paused and i.rule_kind is null and i.due_on is null and i.area_id is null";

    public static ItemRow Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
        r.IsDBNull(5) ? null : new Rule(r.GetString(5), r.GetInt16(6), r.GetString(7), r.IsDBNull(8) ? 0 : r.GetInt16(8)),
        r.IsDBNull(9) ? null : r.GetFieldValue<DateOnly>(9), r.IsDBNull(10) ? null : r.GetFieldValue<DateOnly>(10), r.IsDBNull(11) ? null : r.GetInt16(11),
        r.GetString(12), r.GetBoolean(13), r.GetInt32(14),
        r.IsDBNull(15) ? null : r.GetFieldValue<DateOnly>(15), r.IsDBNull(16) ? null : r.GetFieldValue<DateOnly>(16),
        r.IsDBNull(17) ? null : r.GetGuid(17), r.IsDBNull(18) ? null : r.GetString(18), r.GetBoolean(19), r.IsDBNull(20) ? null : r.GetString(20), null, r.IsDBNull(21) ? null : r.GetFieldValue<TimeOnly>(21), Priority: r.GetInt16(22));

    /// <summary>A completion with its item's title and the name of who did it (null when that account is gone). Columns of <c>k</c>, <c>i</c> and <c>u</c>.</summary>
    public const string CompletionColumns = "k.id, k.item_id, i.title, k.done_on, k.done_at, k.due_on, k.done_by, u.name, k.source";

    public static CompletionRow ReadCompletion(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetFieldValue<DateTimeOffset>(4),
        r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8));
}

/// <param name="Day">The day shown (<c>?day=</c>), or null for today.</param>
public sealed record TodayQuery(DateOnly? Day);

/// <summary>
/// Today (docs/ARCHITECTURE.md, section 6): ONE batch of four statements, (a) every open visible item with its area and the newest day done and settled, (b) the completions
/// of the strip's seven days, (c) the people of the rotating chores with how often each did that chore, (d) who is away this week; <see cref="TodayPlan"/> computes the strip, the
/// rows of the day and whose turn each is, in memory. "Today" is the caller's day in base's zone, never the server clock.
/// The open items are read up to <see cref="Cap"/> (a household has tens; the 10 000 rows of the budget test show what a cap costs).
/// </summary>
[Tool(Main = true)]
public sealed class ReadToday(Zones zones, TimeProvider time) : Service<TodayQuery, TodayView>
{
    public const int Cap = 2000;
    private const int RotationCap = 10000;

    public override ServiceInfo Info => new(Op.Read, "items.read") { ForeignText = true };

    protected override async ValueTask<Result<TodayView>> Run(Call<TodayQuery> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var day = c.In.Day is { } d && Math.Abs(d.DayNumber - today.DayNumber) <= 366 ? d : today;
        return await ReadAsync(c.Sql, c.UserId, today, day, c.Ct);
    }

    /// <summary>
    /// The four statements and the plan for one person on one day: the same rule for the page, the widget and the reminders' worker (which has no request, so it brings its own scope and the person's day).
    /// </summary>
    internal static async Task<TodayView> ReadAsync(SqlScope sql, Guid userId, DateOnly today, DateOnly day, CancellationToken ct)
    {
        var d = await LoadAsync(sql, userId, today, day, ct);
        return TodayPlan.Plan(d.Items, d.Done, today, day, d.Capped, userId, d.Book, d.Inbox);
    }

    /// <summary>What <see cref="ReadAsync"/> plans from: the open items due by the end of the day's week, the week's completions and the rotation book (the reminders look at the items themselves for a turn that moved).</summary>
    internal static async Task<TodayData> LoadAsync(SqlScope sql, Guid userId, DateOnly today, DateOnly day, CancellationToken ct)
    {
        var monday = ItemStats.Monday(day);
        var reach = monday.AddDays(6) > today.AddDays(UpcomingPlan.AheadDays) ? monday.AddDays(6) : today.AddDays(UpcomingPlan.AheadDays);      // "Demnächst · n" on Today and the menu's badge look a week past today
        var batch = sql.Batch();
        var open = batch.Add($"""
            select {ItemSql.Columns}, (select count(*)::int from item l where l.parent_id = i.id and l.deleted_at is null), (select count(*)::int from item l where l.parent_id = i.id and l.deleted_at is null and l.state = 'done'),
              exists (select 1 from google_link g where g.item_id = i.id and g.user_id = $1)
            from item i {ItemSql.CallerJoins}
            where {Visible.Item} and i.parent_id is null and i.state = 'open' and not i.paused and (i.rule_kind is not null or i.due_on <= $2) and {ItemSql.Awake()} and i.holds is distinct from 'project'
            order by i.id limit $3
            """, r => ItemSql.Read(r) with { LinesTotal = r.GetInt32(ItemSql.Width), LinesDone = r.GetInt32(ItemSql.Width + 1), Google = r.GetBoolean(ItemSql.Width + 2) }, userId, reach, Cap + 1);
        // a project is not ticked on Today: its first open step (by position) stands there under the project's title, on the project's day (or today when it has none)
        var steps = batch.Add($"""
            select {ItemSql.Columns}, p.title, p.due_on, (select count(*)::int from item e where e.parent_id = i.parent_id and e.deleted_at is null and (e.position, e.id) <= (i.position, i.id)),
              (select count(*)::int from item e where e.parent_id = i.parent_id and e.deleted_at is null), exists (select 1 from google_link g where g.item_id = i.id and g.user_id = $1)
            from item i join item p on p.id = i.parent_id
            left join area a on a.id = p.area_id and (a.owner_id is null or a.owner_id = $1)
            left join users au on au.id = p.assignee_id and au.state = 'active' and au.hub_ended_at is null and au.roles && array['admin', 'member']::text[]
            left join lateral (select max(k.done_on) filter (where k.source <> 'series') as last_done, max(k.due_on) as last_due from completion k where k.item_id = i.id) h on true
            where {Visible.Item} and p.holds = 'project' and p.state = 'open' and not p.paused and i.state = 'open' and (p.due_on is null or p.due_on <= $2) and {ItemSql.Awake("p")}
              and not exists (select 1 from item e where e.parent_id = i.parent_id and e.deleted_at is null and e.state = 'open' and (e.position, e.id) < (i.position, i.id))
            order by i.id limit $3
            """, r => ItemSql.Read(r) with { Under = r.GetString(ItemSql.Width), DueOn = (r.IsDBNull(ItemSql.Width + 1) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(ItemSql.Width + 1)) ?? today,
                StepNo = r.GetInt32(ItemSql.Width + 2), StepOf = r.GetInt32(ItemSql.Width + 3), Google = r.GetBoolean(ItemSql.Width + 4) }, userId, reach, Cap + 1);
        var done = batch.Add($"""
            select {ItemSql.CompletionColumns}, i.holds, i.rule_kind is not null, i.parent_id is not null, a.name, a.icon from completion k join item i on i.id = k.item_id left join users u on u.id = k.done_by
              left join area a on a.id = i.area_id and (a.owner_id is null or a.owner_id = $1)
            where {Visible.Item} and k.done_on between $2 and $3 order by k.done_at
            """, r => ItemSql.ReadCompletion(r) with { Holds = r.IsDBNull(9) ? null : r.GetString(9), Repeats = r.GetBoolean(10), IsStep = r.GetBoolean(11), AreaName = r.IsDBNull(12) ? null : r.GetString(12), AreaIcon = r.IsDBNull(13) ? null : r.GetString(13) }, userId, monday, monday.AddDays(6));
        var seats = batch.Add($"""
            select r.item_id, r.user_id, u.name, r.sort, (select count(*)::int from completion k where k.item_id = r.item_id and k.done_by = r.user_id)
            from item_rotation r join item i on i.id = r.item_id join users u on u.id = r.user_id
            where {Visible.Item} and {Family.Person} and i.parent_id is null and i.state = 'open' and not i.paused
            order by r.item_id, r.sort limit {RotationCap}
            """, r => (Item: r.GetGuid(0), Seat: new Seat(r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4))), userId);
        var away = batch.Add("select user_id, from_on, to_on from person_away where to_on >= $1 and from_on <= $2",
            r => new AwaySpan(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetFieldValue<DateOnly>(2)), today, monday.AddDays(6));
        // the Eingang's count for the menu: the same rule as the page (Logic/Inbox, ReadInbox)
        var inbox = batch.Add($"select count(*)::int from item i where {Visible.Item} and {ItemSql.InboxWhere}", r => r.GetInt32(0), userId);
        await batch.RunAsync(ct);
        var items = open.Items;
        var capped = items.Count > Cap;
        if (capped) items.RemoveAt(items.Count - 1);
        if (steps.Items.Count > Cap) { steps.Items.RemoveAt(steps.Items.Count - 1); capped = true; }
        items.AddRange(steps.Items);
        var book = RotationBook.Empty;
        if (seats.Items.Count > 0)
        {
            var bySeat = new Dictionary<Guid, List<Seat>>();
            foreach (var (item, seat) in seats.Items)
            {
                if (!bySeat.TryGetValue(item, out var list)) bySeat[item] = list = [];
                list.Add(seat);
            }
            book = new RotationBook(bySeat, away.Items);
        }
        return new TodayData(items, done.Items, book, capped, inbox.Items.Count > 0 ? inbox.Items[0] : 0);
    }
}

internal sealed record TodayData(List<ItemRow> Items, List<CompletionRow> Done, RotationBook Book, bool Capped, int Inbox = 0);

/// <param name="After">The cursor (the lower-case title and the id of the last row), or null for the first page.</param>
/// <param name="Area">Only items of this area, or null.</param>
/// <param name="Kind">"tasks", "chores", "lists", "projects", or null for all (see <see cref="ItemRow.Kind"/>).</param>
/// <param name="Words">Words in the title or the note, or null.</param>
/// <param name="Label">Only items with this label, or null. A label the caller may not use matches nothing (it is no error, the list is empty).</param>
/// <param name="Person">Only items given to this person (an id from list_people), or null.</param>
/// <param name="Priority">Only items of this priority: 1 first, 2 normal, 3 last; or null.</param>
/// <param name="Sort">One of <see cref="ListItems.Sorts"/>; anything else is the due day. The title is ordered by the database and paged by cursor; the other keys depend on the next due day (a rule, not a column), so they order up to <see cref="ListItems.SortCap"/> rows in memory and page by an offset (the cursor is the number of rows already shown, docs/DECISIONS.md, 2026-12-13).</param>
public sealed record ItemsQuery(string? After = null, int Limit = 50, Guid? Area = null, string? Kind = null, string? Words = null, string? Sort = null, bool Ascending = true, Guid? Label = null, Guid? Person = null, int? Priority = null);

/// <summary>How many items of each kind the list holds (before a kind is chosen): the numbers on the chips.</summary>
public readonly record struct KindCounts(int Tasks, int Chores, int Lists, int Projects)
{
    public int Of(string? kind) => kind switch { "tasks" => Tasks, "chores" => Chores, "lists" => Lists, "projects" => Projects, _ => Tasks + Chores + Lists + Projects };
}

/// <param name="AreaCounts">How many items of each area the list shows (the same condition as the rows: open or done today), for the chips; an area without any is not in it.</param>
/// <param name="Late">How many of the items the list shows are late, over all of them and not only the page's rows (the head's number).</param>
public sealed record ItemList(Page<ItemRow> Items, DateOnly Today, bool Capped = false, KindCounts Counts = default, IReadOnlyDictionary<Guid, int>? AreaCounts = null, int Late = 0);

/// <summary>
/// Every visible item that is open, or was done today, one bounded page by cursor (LIST-01) with the area, the history and the lines that the next due day, the kind and the progress need. Two statements in one batch:
/// the rows, and how many there are of each kind. A row that was done today stays, with its state "done", so the list says what has been done as well (the owner's mockups, 2026-12-09).
/// </summary>
[Tool(Main = true)]
public sealed class ListItems(Zones zones, TimeProvider time) : Service<ItemsQuery, ItemList>
{
    /// <summary>The keys the list sorts by (the page's columns).</summary>
    public static readonly string[] Sorts = ["due", "title", "kind", "area", "who", "state"];

    /// <summary>The kinds the list filters by.</summary>
    public static readonly string[] Kinds = ["tasks", "chores", "lists", "projects"];

    /// <summary>How many rows a sort other than the title reads (the household's open items; more are said to be cut).</summary>
    public const int SortCap = 300;

    public override ServiceInfo Info => new(Op.Read, "items.read") { ForeignText = true };

    /// <summary>The condition of a kind (<c>$n</c> is its word): what an item holds wins over its rule.</summary>
    private const string KindIs = "case $3 when 'tasks' then i.holds is null and i.rule_kind is null when 'chores' then i.holds is null and i.rule_kind is not null when 'lists' then i.holds = 'checklist' when 'projects' then i.holds = 'project' end";

    protected override Error? Validate(ItemsQuery input)
    {
        var v = new Validator();
        v.Int("limit", input.Limit, 1, PageRequest.MaxLimit);
        if (input.Priority is < 1 or > 3) v.Fail("priority", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<ItemList>> Run(Call<ItemsQuery> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var sort = Array.IndexOf(Sorts, c.In.Sort) >= 0 ? c.In.Sort! : "due";
        var byTitle = sort == "title" && c.In.Ascending;       // the cursor walks up the titles; every other order is read whole (SortCap) and ordered in memory
        string? afterTitle = null; Guid? afterId = null;
        if (byTitle && Cursor.TryDecode(c.In.After, 2, out var parts) && Guid.TryParse(parts[1], out var id)) { afterTitle = parts[0]; afterId = id; }
        var kind = Array.IndexOf(Kinds, c.In.Kind) >= 0 ? c.In.Kind : null;
        var search = string.IsNullOrWhiteSpace(c.In.Words) ? null : "%" + c.In.Words.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var take = byTitle ? c.In.Limit + 1 : SortCap + 1;
        const string shown = "i.parent_id is null and (i.state = 'open' or (i.state = 'done' and exists (select 1 from completion k where k.item_id = i.id and k.done_on = $8)))";
        var batch = c.Sql.Batch();
        var rows = batch.Add($"""
            select {ItemSql.Columns}, (select count(*)::int from item l where l.parent_id = i.id and l.deleted_at is null), (select count(*)::int from item l where l.parent_id = i.id and l.deleted_at is null and l.state = 'done')
            from item i {ItemSql.CallerJoins}
            where {Visible.Item} and {shown}
              and ($2::uuid is null or i.area_id = $2)
              and ($3::text is null or {KindIs})
              and ($4::text is null or (lower(i.title), i.id) > ($4, $5::uuid))
              and ($7::text is null or i.title ilike $7 or i.note ilike $7)
              and ($9::uuid is null or exists (select 1 from item_label il join label l on l.id = il.label_id where il.item_id = i.id and il.label_id = $9 and {Visible.Label}))
              and ($10::uuid is null or i.assignee_id = $10)
              and ($11::smallint is null or i.priority = $11)
              and ($2::uuid is not null or $7::text is not null or {ItemSql.Awake()})
            order by lower(i.title), i.id limit $6
            """, r => ItemSql.Read(r) with { LinesTotal = r.GetInt32(ItemSql.Width), LinesDone = r.GetInt32(ItemSql.Width + 1) }, c.UserId, c.In.Area, kind, afterTitle, afterId, take, search, today, c.In.Label, c.In.Person, (short?)c.In.Priority);
        var counts = batch.Add($"""
            select count(*) filter (where i.holds is null and i.rule_kind is null)::int, count(*) filter (where i.holds is null and i.rule_kind is not null)::int,
                   count(*) filter (where i.holds = 'checklist')::int, count(*) filter (where i.holds = 'project')::int
            from item i where {Visible.Item} and {shown.Replace("$8", "$2")} and {ItemSql.Awake()}
            """, r => new KindCounts(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)), c.UserId, today);
        // the area chips count what the list shows, not everything the area holds (the settings page counts that: ListAreas)
        var byArea = batch.Add($"select i.area_id, count(*)::int from item i where {Visible.Item} and i.area_id is not null and {shown.Replace("$8", "$2")} group by i.area_id", r => (Area: r.GetGuid(0), Count: r.GetInt32(1)), c.UserId, today);
        // the late ones over all that is shown (the rows are only a page): the due day is worked out in code, so the open ones are read whole
        var open = batch.Add($"""
            select {ItemSql.Columns}
            from item i {ItemSql.CallerJoins}
            where {Visible.Item} and i.parent_id is null and i.state = 'open' and not i.paused and {ItemSql.Awake()}
            limit {SortCap * 7}
            """, ItemSql.Read, c.UserId);
        await batch.RunAsync(c.Ct);
        var kinds = counts.Items.Count > 0 ? counts.Items[0] : default;
        var areaCounts = byArea.Items.ToDictionary(a => a.Area, a => a.Count);
        var late = open.Items.Count(r => Rank(r, today) == 0);
        var list = rows.Items;
        if (byTitle) return new ItemList(Page<ItemRow>.From(list, c.In.Limit, r => Cursor.Encode(r.Title.ToLowerInvariant(), r.Id.ToString("N"))), today, Counts: kinds, AreaCounts: areaCounts, Late: late);
        var capped = list.Count > SortCap;
        if (capped) list.RemoveAt(list.Count - 1);
        var offset = int.TryParse(c.In.After, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var skip) && skip < SortCap ? Math.Min(skip, list.Count) : 0;
        var key = sort;
        list.Sort((x, y) =>
        {
            var d = key switch
            {
                "title" => string.Compare(x.Title, y.Title, StringComparison.CurrentCultureIgnoreCase),
                "kind" => string.Compare(x.Kind, y.Kind, StringComparison.Ordinal),
                "area" => string.Compare(x.AreaName ?? "\uffff", y.AreaName ?? "\uffff", StringComparison.CurrentCultureIgnoreCase),
                "who" => string.Compare(x.AssigneeName ?? "\uffff", y.AssigneeName ?? "\uffff", StringComparison.CurrentCultureIgnoreCase),
                "state" => Rank(x, today).CompareTo(Rank(y, today)),
                _ => (IsDone(x, today) ? today : TodayPlan.Due(x) ?? DateOnly.MaxValue).CompareTo(IsDone(y, today) ? today : TodayPlan.Due(y) ?? DateOnly.MaxValue),
            };
            if (d == 0) d = string.Compare(x.Title, y.Title, StringComparison.CurrentCultureIgnoreCase);
            return c.In.Ascending ? d : -d;
        });
        // the order is made in memory, so its pages are too: the offset is the cursor of every order but the title's
        var more = list.Count > offset + c.In.Limit;
        var pageRows = list.GetRange(offset, Math.Min(c.In.Limit, list.Count - offset));
        return new ItemList(new Page<ItemRow>(pageRows, more ? (offset + c.In.Limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null), today, capped, kinds, areaCounts, late);
    }

    /// <summary>Whether the row was done today: a one-off item that is done, or a chore whose newest completion is today.</summary>
    public static bool IsDone(ItemRow r, DateOnly today) => r.State == "done" || (r.Rule is not null && r.LastDoneOn == today);

    /// <summary>How urgent an item is: late, due today, planned, no day, paused, done today.</summary>
    public static int Rank(ItemRow r, DateOnly today)
    {
        if (IsDone(r, today)) return 5;
        if (r.Paused) return 4;
        if (TodayPlan.Due(r) is not { } due) return 3;
        if (due < today) return 0;
        return due == today ? 1 : 2;
    }
}

/// <summary>One visible open item as the list's row, for its panel: the same columns and the same visibility as the list (DATA-03), another person's private item is not found.</summary>
public sealed class ReadItemRow(Zones zones, TimeProvider time) : Service<Guid, ItemList>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<ItemList>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"""
            select {ItemSql.Columns} from item i {ItemSql.CallerJoins}
            where {Visible.Item} and i.id = $2 and i.state = 'open'
            """, ItemSql.Read, c.Ct, c.UserId, c.In);
        if (rows.Count == 0) return Error.NotFound("item", "No such item.");
        return new ItemList(new Page<ItemRow>(rows, null), Days.Today(zones, c.Caller, time));
    }
}

/// <summary>
/// One item with its numbers (docs/ARCHITECTURE.md, section 6): ONE batch of seven statements, the item (visible, with its area and history), its completions of the last
/// year and a week (the 52 squares, the last 30 days and the newest 20, and who did it how often), the newest eleven days done of three years (the usual gap), the people it is shared
/// with, the people of its rotation with their counts and who is away today, and its lines or steps. Another person's private item is 404.
/// </summary>
[Tool(Main = true)]
public sealed class ReadItem(Zones zones, TimeProvider time) : Service<Guid, ItemView>
{
    /// <summary>At most this many lines or steps of one item are read (and added: <see cref="AddLine"/>); a household has a few dozen.</summary>
    public const int LineCap = 200;

    public override ServiceInfo Info => new(Op.Read, "items.read") { ForeignText = true };

    private sealed record Head(ItemRow Item, string Note, Guid? AreaId, bool Mine, int Total, ItemPlanning Planning, Guid? Parent, Guid? Owner, string? Creator, DateTimeOffset CreatedAt);

    protected override async ValueTask<Result<ItemView>> Run(Call<Guid> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var yearStart = ItemStats.Monday(today).AddDays(-7 * (ItemStats.Weeks - 1));
        var monthStart = new DateOnly(today.Year, today.Month, 1).AddMonths(-11);
        if (monthStart < yearStart) yearStart = monthStart;       // the twelve month squares reach back to the first of the month a year ago
        var batch = c.Sql.Batch();
        var head = batch.Add($"""
            select {ItemSql.Columns}, i.note, a.id, i.owner_id = $1, (select count(*)::int from completion k join item ki on ki.id = k.item_id where ki.id = i.id or ki.parent_id = i.id), i.priority, i.min_part_minutes, i.splittable, i.not_before, i.no_reminder, i.parent_id, i.owner_id, (select u.name from users u where u.id = i.created_by), i.created_at
            from item i {ItemSql.CallerJoins} where {Visible.Item} and i.id = $2
            """, r => new Head(ItemSql.Read(r), r.GetString(ItemSql.Width), r.IsDBNull(ItemSql.Width + 1) ? null : r.GetGuid(ItemSql.Width + 1), !r.IsDBNull(ItemSql.Width + 2) && r.GetBoolean(ItemSql.Width + 2), r.GetInt32(ItemSql.Width + 3),
                new ItemPlanning(r.GetInt16(ItemSql.Width + 4), r.IsDBNull(ItemSql.Width + 5) ? null : r.GetInt16(ItemSql.Width + 5), r.GetBoolean(ItemSql.Width + 6), r.IsDBNull(ItemSql.Width + 7) ? null : r.GetFieldValue<DateOnly>(ItemSql.Width + 7), r.GetBoolean(ItemSql.Width + 8)), r.IsDBNull(ItemSql.Width + 9) ? null : r.GetGuid(ItemSql.Width + 9), r.IsDBNull(ItemSql.Width + 10) ? null : r.GetGuid(ItemSql.Width + 10),
                r.IsDBNull(ItemSql.Width + 11) ? null : r.GetString(ItemSql.Width + 11), r.GetFieldValue<DateTimeOffset>(ItemSql.Width + 12)), c.UserId, c.In);
        var year = batch.Add($"""
            select {ItemSql.CompletionColumns} from completion k join item i on i.id = k.item_id left join users u on u.id = k.done_by
            where {Visible.Item} and (k.item_id = $2 or i.parent_id = $2) and k.done_on >= $3 order by k.done_on desc, k.done_at desc limit 2000
            """, ItemSql.ReadCompletion, c.UserId, c.In, yearStart);
        var gaps = batch.Add($"""
            select distinct k.done_on from completion k join item i on i.id = k.item_id
            where {Visible.Item} and k.item_id = $2 and k.done_on > $3 order by k.done_on desc limit {ItemStats.GapCount + 1}
            """, r => r.GetFieldValue<DateOnly>(0), c.UserId, c.In, today.AddDays(-365 * ItemStats.GapYears));
        var shared = batch.Add($"""
            select u.id, u.name from item_share s join item i on i.id = s.item_id join users u on u.id = s.user_id
            where {Visible.Item} and {Family.Person} and i.id = $2 order by lower(u.name), u.id
            """, r => new PersonRow(r.GetGuid(0), r.GetString(1)), c.UserId, c.In);
        var seats = batch.Add($"""
            select r.user_id, u.name, r.sort, (select count(*)::int from completion k where k.item_id = r.item_id and k.done_by = r.user_id)
            from item_rotation r join item i on i.id = r.item_id join users u on u.id = r.user_id
            where {Visible.Item} and {Family.Person} and i.id = $2 order by r.sort
            """, r => new Seat(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)), c.UserId, c.In);
        var away = batch.Add("select user_id, from_on, to_on from person_away where to_on >= $1 and from_on <= $1",
            r => new AwaySpan(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetFieldValue<DateOnly>(2)), today);
        // the lines of a checklist or the steps of a project: seen exactly by who sees the parent (Visible.Item on a child asks for the parent)
        var lines = batch.Add($"""
            select i.id, i.title, i.state, i.version, (select k.id from completion k where k.item_id = i.id order by k.done_at desc limit 1), i.minutes, (select max(k.done_on) from completion k where k.item_id = i.id)
            from item i where i.parent_id = $2 and {Visible.Item} order by i.position nulls last, lower(i.title), i.id limit {LineCap}
            """, r => new LineRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.IsDBNull(5) ? null : r.GetInt16(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6)), c.UserId, c.In);
        // the labels of the item: only those the reader may use (the same statement as the rows' ReadItemLabels)
        var labels = batch.Add(Labels.OfItems, r => new ItemLabel(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)), c.UserId, new[] { c.In });
        // the slot calendar planned for the READER only (another person's slot of a shared item is never read)
        var slot = batch.Add("select s.start_at, s.end_at from plan_slot s where s.item_id = $2 and s.user_id = $1 order by s.start_at limit 1", r => new SlotSpan(r.GetFieldValue<DateTimeOffset>(0), r.GetFieldValue<DateTimeOffset>(1)), c.UserId, c.In);
        await batch.RunAsync(c.Ct);
        if (head.Items.Count == 0) return Error.NotFound();
        var h = head.Items[0];
        var done = year.Items;
        var due = TodayPlan.Due(h.Item);
        var (weeks, legend) = ItemStats.Year(done.ConvertAll(k => (k.DoneOn, k.DoneBy, k.DoneByName)), today);
        var last = done.Count > 0 ? done[0] : null;
        var shown = h.Item with { LinesTotal = lines.Items.Count, LinesDone = lines.Items.Count(l => l.State == "done") };      // F29: the page's progress counts its own lines
        return new ItemView(shown, h.Note, h.AreaId, today, h.Item.State == "open" ? due : null, due is { } d && d < today && h.Item.State == "open" ? today.DayNumber - d.DayNumber : 0,
            last, ItemStats.UsualGap(gaps.Items, today), ItemStats.CountIn(done.ConvertAll(k => k.DoneOn), today, 30), h.Total, weeks, legend,
            done.Count > 20 ? done.GetRange(0, 20).ToArray() : done.ToArray(), h.Mine,
            ItemStats.PerPerson(done.ConvertAll(k => (k.DoneOn, k.DoneBy, k.DoneByName)), today), shared.Items.ToArray(), seats.Items.ToArray(),
            h.Item.Rotates ? Rotation.Next(seats.Items, away.Items, today) : null,
            away.Items.ConvertAll(a => a.User).ToArray(), lines.Items.ToArray(), h.Planning, ItemStats.Months(done.ConvertAll(k => (k.DoneOn, k.DoneBy, k.DoneByName)), today), labels.Items.ToArray(), h.Parent, slot.Items.Count > 0 && h.Item.State == "open" ? slot.Items[0] : null, h.Owner, h.Creator, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(h.CreatedAt, zones.For(c.Caller)).DateTime));
    }
}

/// <summary>The areas the person may use: the household's and their own, by name.</summary>
[Tool(Main = true)]
public sealed class ListAreas : Service<None, AreaRow[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<AreaRow[]>> Run(Call<None> c) =>
        (await c.Sql.QueryAsync($"""
            select a.id, a.name, a.icon, a.owner_id is null, (select count(*)::int from item i where i.area_id = a.id and {Visible.Item}), a.color::int, a.resting
            from area a where {Visible.Area} order by a.sort, lower(a.name), a.id
            """, r => new AreaRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4), r.IsDBNull(5) ? null : r.GetInt32(5), r.GetBoolean(6)), c.Ct, c.UserId)).ToArray();
}
