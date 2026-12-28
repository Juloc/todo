using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Words">Words in the title or the note; a search looks through everything the person may see.</param>
/// <param name="Labels">Only rows with one of these labels.</param>
/// <param name="Opened">Areas the person opened: a resting one among them is shown.</param>
public sealed record BoardQuery(string? Words = null, Guid[]? Labels = null, Guid[]? Opened = null);

/// <summary>
/// The rows of the one list (docs/ARCHITECTURE.md, section 7): every open item the person may see (a project by its next step, with its day) and what was done today with its completion (so it can be taken back). One batch.
/// The search and the label filter are asked of the database, so the cap on open items (<see cref="ReadToday.Cap"/>) cuts only among those asked for; the other filters and the stretches are the page's
/// (<see cref="Todo.Components.OneList"/>). The person of a row is worked out as <see cref="ReadToday"/> does it (given to, or whose turn of a rotation).
/// The menu's numbers are counted on their own, whatever the search and the labels are.
/// </summary>
[NoTool("the list of the pages; a tool reads with read_today and list_items")]
public sealed class ReadBoard(Zones zones, TimeProvider time) : Service<BoardQuery, BoardView>
{
    private const int MaxDone = 50, Read = ReadToday.Cap;

    public override ServiceInfo Info => new(Op.Read, "items.read");

    /// <param name="LabelsOf">The item whose labels the label filter asks: itself, or the project of a step.</param>
    private sealed record Open(ItemRow Item, Guid? AreaId, Guid? Owner, bool Matches, Guid LabelsOf, DateTimeOffset Made);
    private sealed record Done(CompletionRow Completion, Guid? AreaId, bool Household, Guid? Owner, bool Matches);

    protected override async ValueTask<Result<BoardView>> Run(Call<BoardQuery> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var words = string.IsNullOrWhiteSpace(c.In.Words) ? null : c.In.Words.Trim();
        var like = words is null ? null : "%" + words.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        const string more = $"""
            , a.id, i.owner_id, ($2::text is null or i.title ilike $2 or i.note ilike $2),
              (select count(*)::int from item l where l.parent_id = i.id and l.deleted_at is null), (select count(*)::int from item l where l.parent_id = i.id and l.deleted_at is null and l.state = 'done'),
              exists (select 1 from google_link g where g.item_id = i.id and g.user_id = $1)
            """;
        var wantLabels = c.In.Labels is { Length: > 0 } wl ? wl : null;
        // without a search a project stands by its next step; a search (and a project without an open step) shows the project itself
        var byDay = words is null;
        var opened = c.In.Opened ?? [];
        // a resting area's items only for a search and for who opens that area (the parameter is named by each statement)
        static string Seen(string alias, int at) => $"(${at}::uuid[] is null or {alias}.area_id = any(${at}) or {ItemSql.Awake(alias)})";
        var batch = c.Sql.Batch();
        var top = batch.Add($"""
            select {ItemSql.Columns}{more}, i.created_at
            from item i {ItemSql.CallerJoins}
            where {Visible.Item} and i.parent_id is null and i.state = 'open'
              and ($2::text is null or i.title ilike $2 or i.note ilike $2)
              and ($4 and i.holds = 'project' and exists (select 1 from item l where l.parent_id = i.id and l.deleted_at is null and l.state = 'open')) is not true
              and ($5::uuid[] is null or exists (select 1 from item_label il join label l on l.id = il.label_id where il.item_id = i.id and il.label_id = any($5) and {Visible.Label}))
              and {Seen("i", 6)}
            order by (i.rule_kind is null), i.due_on nulls last, i.id limit $3
            """, r => new Open(ItemSql.Read(r) with { LinesTotal = r.GetInt32(ItemSql.Width + 3), LinesDone = r.GetInt32(ItemSql.Width + 4), Google = r.GetBoolean(ItemSql.Width + 5) },
                Id(r, ItemSql.Width), Id(r, ItemSql.Width + 1), r.GetBoolean(ItemSql.Width + 2), r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(ItemSql.Width + 6)), c.UserId, like, Read + 1, byDay, wantLabels, words is null ? opened : null);
        // a project is not ticked in a day's list: its first open step stands there under the project's title, on the project's day (today when it has none), as on Today (ReadToday)
        var steps = batch.Add($"""
            select {ItemSql.Columns}, a.id, p.owner_id, ($2::text is null or i.title ilike $2 or i.note ilike $2), p.title, p.due_on,
              (select count(*)::int from item e where e.parent_id = i.parent_id and e.deleted_at is null and (e.position, e.id) <= (i.position, i.id)),
              (select count(*)::int from item e where e.parent_id = i.parent_id and e.deleted_at is null), exists (select 1 from google_link g where g.item_id = i.id and g.user_id = $1), i.parent_id, i.created_at
            from item i join item p on p.id = i.parent_id
            left join area a on a.id = p.area_id and (a.owner_id is null or a.owner_id = $1)
            left join users au on au.id = p.assignee_id and au.state = 'active' and au.roles && array['admin', 'member']::text[]
            left join lateral (select max(k.done_on) as last_done, max(k.due_on) as last_due from completion k where k.item_id = i.id) h on true
            where {Visible.Item} and p.holds = 'project' and p.state = 'open' and not p.paused and i.state = 'open'
              and not exists (select 1 from item e where e.parent_id = i.parent_id and e.deleted_at is null and e.state = 'open' and (e.position, e.id) < (i.position, i.id))
              and {Seen("p", 4)}
            order by i.id limit $3
            """, r => new Open(ItemSql.Read(r) with { Under = r.GetString(ItemSql.Width + 3), DueOn = (r.IsDBNull(ItemSql.Width + 4) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(ItemSql.Width + 4)) ?? today,
                    StepNo = r.GetInt32(ItemSql.Width + 5), StepOf = r.GetInt32(ItemSql.Width + 6), Google = r.GetBoolean(ItemSql.Width + 7) },
                Id(r, ItemSql.Width), Id(r, ItemSql.Width + 1), r.GetBoolean(ItemSql.Width + 2), r.GetGuid(ItemSql.Width + 8), r.GetFieldValue<DateTimeOffset>(ItemSql.Width + 9)), c.UserId, like, Read + 1, words is null ? opened : null);
        // the menu's numbers, on their own, whatever the list shows: the database counts what a row decides (Alle, and a task by its day); a repeating item's next day is worked out here, and a project stands in a day's list by its next step (steps)
        var tasks = batch.Add($"""
            select count(*)::int from item i where {Visible.Item} and i.parent_id is null and i.state = 'open' and not i.paused and i.rule_kind is null and i.holds is distinct from 'project' and i.due_on = $2 and {ItemSql.Awake()}
            """, r => r.GetInt32(0), c.UserId, today);
        var chores = batch.Add($"""
            select {ItemSql.Columns} from item i {ItemSql.CallerJoins}
            where {Visible.Item} and i.parent_id is null and i.state = 'open' and not i.paused and i.holds is distinct from 'project' and i.rule_kind is not null and {ItemSql.Awake()}
            order by i.id limit $2
            """, ItemSql.Read, c.UserId, Read);
        var done = batch.Add($"""
            select {ItemSql.CompletionColumns}, i.holds, i.rule_kind is not null, i.parent_id is not null, a.name, a.icon, a.id, i.owner_id is null, i.owner_id, ($3::text is null or i.title ilike $3 or i.note ilike $3)
            from completion k join item i on i.id = k.item_id left join users u on u.id = k.done_by left join area a on a.id = i.area_id and (a.owner_id is null or a.owner_id = $1)
            where {Visible.Item} and k.done_on = $2 order by k.done_at desc limit {MaxDone}
            """, r => new Done(ItemSql.ReadCompletion(r) with { Holds = r.IsDBNull(9) ? null : r.GetString(9), Repeats = r.GetBoolean(10), IsStep = r.GetBoolean(11), AreaName = r.IsDBNull(12) ? null : r.GetString(12), AreaIcon = r.IsDBNull(13) ? null : r.GetString(13) },
                Id(r, 14), r.GetBoolean(15), Id(r, 16), r.GetBoolean(17)), c.UserId, today, like);
        var rotas = Rotas.Add(batch, c.UserId, today);
        var areas = batch.Add($"select a.id, a.name, a.icon, a.owner_id is null, a.color::int, a.resting from area a where {Visible.Area} order by a.sort, lower(a.name), a.id",
            r => new BoardArea(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.GetBoolean(5)), c.UserId);
        var people = batch.Add($"select u.id, u.name from users u where {Family.Person} order by lower(u.name), u.id", r => new PersonRow(r.GetGuid(0), r.GetString(1)));
        var labels = batch.Add($"select l.id, l.name from label l where {Visible.Label} order by l.owner_id is not null, lower(l.name), l.id", r => new CaptureLabel(r.GetGuid(0), r.GetString(1)), c.UserId);
        var rowLabels = batch.Add($"""
            select il.item_id, l.id, l.name, l.colour::int, l.owner_id is null
            from item_label il join item i on i.id = il.item_id join label l on l.id = il.label_id
            where {Visible.Item} and {Visible.Label} and i.state = 'open' order by il.item_id, lower(l.name), l.id
            """, r => new ItemLabel(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)), c.UserId);
        var slots = batch.Add("select distinct on (s.item_id) s.item_id, s.start_at, s.end_at from plan_slot s where s.user_id = $1 order by s.item_id, s.start_at",
            r => new ItemSlot(r.GetGuid(0), new SlotSpan(r.GetFieldValue<DateTimeOffset>(1), r.GetFieldValue<DateTimeOffset>(2))), c.UserId);
        // what was done today also carries its labels when the label filter is on
        var doneLabels = batch.Add($"""
            select distinct i.id, il.label_id from completion k join item i on i.id = k.item_id join item_label il on il.item_id = coalesce(i.parent_id, i.id) join label l on l.id = il.label_id
            where {Visible.Item} and {Visible.Label} and k.done_on = $2
            """, r => (Item: r.GetGuid(0), Label: r.GetGuid(1)), c.UserId, today);
        // where something was ever done, for the way to "Erledigt": each asks only until the first hit
        const string did = "completion k join item i on i.id = k.item_id left join item p on p.id = i.parent_id";
        var past = batch.Add($"""
            select 0, null::uuid where exists (select 1 from {did} where {Visible.Item})
            union all select 1, a.id from area a where {Visible.Area} and exists (select 1 from {did} where {Visible.Item} and coalesce(i.area_id, p.area_id) = a.id)
            union all select 2, u.id from users u where {Family.Person} and exists (select 1 from {did} where {Visible.Item} and k.done_by = u.id)
            """, r => (Kind: r.GetInt32(0), Id: Id(r, 1)), c.UserId);
        await batch.RunAsync(c.Ct);

        var capped = top.Items.Count > Read || steps.Items.Count > Read;
        var book = rotas();
        var itemLabels = rowLabels.Items.ToLookup(l => l.ItemId, l => l.LabelId);
        var doneLabel = doneLabels.Items.ToLookup(l => l.Item, l => l.Label);
        bool Passes(IEnumerable<Guid> has) => wantLabels is null || has.Any(wantLabels.Contains);

        // the menu's number: what is due today (not what lies late), whatever the list shows: the database counts a task by its day; a repeating item's next day is worked out here, and a project counts by its next step (steps)
        var todayOpen = tasks.Items[0] + chores.Items.Concat(steps.Items.Take(Read).Where(o => o.AreaId is not { } a || !areas.Items.Any(x => x.Id == a && x.Resting)).Select(o => o.Item)).Count(item => TodayPlan.Due(item) == today);
        var counts = new BoardCounts(todayOpen);

        var source = byDay ? top.Items.Take(Read).Concat(steps.Items.Take(Read)) : top.Items.Take(Read);
        var rows = new List<BoardRow>();
        foreach (var o in source)
        {
            if (!o.Matches) continue;
            var due = TodayPlan.Due(o.Item);
            var turn = TodayPlan.Turn(o.Item, book, due is { } at && at > today ? at : today);
            var person = turn.Id ?? (o.Item.Household ? null : o.Owner);
            if (!Passes(itemLabels[o.LabelsOf])) continue;
            var late = due is { } l && l < today ? today.DayNumber - l.DayNumber : 0;
            rows.Add(new BoardRow(o.Item, due, late, null, o.AreaId, person, turn.Name, o.Made));
        }
        rows.Sort(BoardRow.Compare);
        foreach (var x in done.Items)
            {
                var k = x.Completion;
                if (!x.Matches || !Passes(doneLabel[k.ItemId])) continue;
                var item = new ItemRow(k.ItemId, k.ItemTitle, x.Household, k.AreaName, k.AreaIcon, k.Repeats ? new Rule("every", 1, "day", 0) : null, null, null, null, "done", false, 0, k.DoneOn, k.DueOn, Holds: k.Holds, StepOf: k.IsStep ? 1 : 0);
                rows.Add(new BoardRow(item, k.DoneOn, 0, k, x.AreaId, k.DoneBy, k.DoneByName));
            }
        return new BoardView(today, [.. rows], capped, [.. areas.Items], [.. people.Items], [.. labels.Items], [.. rowLabels.Items], [.. slots.Items], counts,
            new DoneSomewhere(past.Items.Any(x => x.Kind == 0), past.Items.Where(x => x.Kind == 1).Select(x => x.Id!.Value).ToHashSet(), past.Items.Where(x => x.Kind == 2).Select(x => x.Id!.Value).ToHashSet()));
    }

    private static Guid? Id(Npgsql.NpgsqlDataReader r, int at) => r.IsDBNull(at) ? null : r.GetGuid(at);
}

/// <summary>The rotations and the away days of the open top-level items a person sees, as two statements of a batch: who is next of a chore that takes turns (the list and "Aufräumen").</summary>
internal static class Rotas
{
    private const int Cap = 10000;

    /// <summary>Adds the statements; the answer is read after the batch ran.</summary>
    public static Func<RotationBook> Add(SqlBatch batch, Guid user, DateOnly today)
    {
        var seats = batch.Add($"""
            select r.item_id, r.user_id, u.name, r.sort, (select count(*)::int from completion k where k.item_id = r.item_id and k.done_by = r.user_id)
            from item_rotation r join item i on i.id = r.item_id join users u on u.id = r.user_id
            where {Visible.Item} and {Family.Person} and i.parent_id is null and i.state = 'open' and not i.paused
            order by r.item_id, r.sort limit {Cap}
            """, r => (Item: r.GetGuid(0), Seat: new Seat(r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetInt32(4))), user);
        var away = batch.Add("select user_id, from_on, to_on from person_away where to_on >= $1 and from_on <= $2",
            r => new AwaySpan(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetFieldValue<DateOnly>(2)), today, today.AddDays(366));
        return () =>
        {
            var bySeat = new Dictionary<Guid, List<Seat>>();
            foreach (var (item, seat) in seats.Items)
            {
                if (!bySeat.TryGetValue(item, out var list)) bySeat[item] = list = [];
                list.Add(seat);
            }
            return bySeat.Count == 0 ? RotationBook.Empty : new RotationBook(bySeat, away.Items);
        };
    }
}
