using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="One">The item whose note is wanted too, or null.</param>
public sealed record TidyQuery(Guid? One = null);

/// <param name="Day">The day it is due: the past day that makes it overdue.</param>
/// <param name="Block">A block of <see cref="TidyBlocks"/>.</param>
/// <param name="PersonId">Who it is for (given to, whose turn, or the owner of a private one); null: the household's.</param>
/// <param name="Google">It has a task at Google (or one is on its way there), so a change of it goes to Google.</param>
/// <param name="Note">Only for the item <see cref="TidyQuery.One"/> names.</param>
/// <param name="Rule">How a repeating one comes back, else null.</param>
public sealed record TidyItem(Guid Id, string Title, DateOnly Day, int LateDays, string Block, Guid? AreaId, string? AreaName,
    Guid? PersonId, string? PersonName, ItemLabel[] Labels, bool Repeats, bool Google, string? Note, Rule? Rule = null, string? AreaIcon = null, bool Household = false, bool Foreign = false);

/// <summary>An area the reader may file an item in.</summary>
public sealed record TidyArea(Guid Id, string Name, bool Household);

/// <param name="Monday">The day "Monday" of <see cref="TidyChoice.What"/> means now.</param>
/// <param name="Items">Oldest first, at most <see cref="Tidy.Max"/>.</param>
/// <param name="Capped">There are more than these.</param>
/// <param name="Areas">The reader's areas, in their order.</param>
public sealed record TidyList(DateOnly Today, DateOnly Monday, TidyItem[] Items, bool Capped, TidyArea[] Areas);

/// <summary>What "Aufräumen" is about: the reader's overdue open items of the top level, the same as the column "Überfällig" of <see cref="ReadBoard"/> (not paused, no project and no step of one). One batch.</summary>
[NoTool("the window of the page; a tool reads with list_items")]
public sealed class ReadTidy(Zones zones, TimeProvider time) : Service<TidyQuery, TidyList>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    private sealed record Open(ItemRow Item, Guid? AreaId, Guid? Owner, string? OwnerName, string? Note);

    protected override async ValueTask<Result<TidyList>> Run(Call<TidyQuery> c) =>
        await ReadAsync(c.Sql, c.UserId, Days.Today(zones, c.Caller, time), c.In.One, c.Ct);

    /// <summary>The read itself, for the page's service and for the proposal (<see cref="Todo.Ai.ProposeTidy"/>).</summary>
    internal static async Task<TidyList> ReadAsync(SqlScope sql, Guid user, DateOnly today, Guid? one, CancellationToken ct)
    {
        var batch = sql.Batch();
        var open = batch.Add($"""
            select {ItemSql.Columns}, a.id, i.owner_id, (select u.name from users u where u.id = i.owner_id), case when i.id = $3 then i.note end,
              {Tidy.GoesToGoogle("i.id")}
            from item i {ItemSql.CallerJoins}
            where {Visible.Item} and {Tidy.Candidates} and (i.rule_kind is not null or i.due_on < $2)
            order by (i.rule_kind is null), i.due_on, i.id limit $4
            """, r => new Open(ItemSql.Read(r) with { Google = r.GetBoolean(ItemSql.Width + 4) }, r.IsDBNull(ItemSql.Width) ? null : r.GetGuid(ItemSql.Width),
                r.IsDBNull(ItemSql.Width + 1) ? null : r.GetGuid(ItemSql.Width + 1), r.TextOrNull(ItemSql.Width + 2), r.TextOrNull(ItemSql.Width + 3)),
            user, today, one, ReadToday.Cap + 1);
        var labels = batch.Add($"""
            select il.item_id, l.id, l.name, l.colour::int, l.owner_id is null
            from item_label il join item i on i.id = il.item_id join label l on l.id = il.label_id
            where {Visible.Item} and {Visible.Label} and {Tidy.Candidates} order by il.item_id, lower(l.name), l.id
            """, r => new ItemLabel(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)), user);
        var rotas = Rotas.Add(batch, user, today);
        var areas = batch.Add($"select a.id, a.name, a.owner_id is null from area a where {Visible.Area} order by a.sort, lower(a.name)", r => new TidyArea(r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), user);
        await batch.RunAsync(ct);

        var book = rotas();
        var of = labels.Items.ToLookup(l => l.ItemId);
        var late = new List<(Open Row, DateOnly Due)>();
        foreach (var o in open.Items.Take(ReadToday.Cap))
            if (TodayPlan.Due(o.Item) is { } due && due < today) late.Add((o, due));
        late.Sort((a, b) => a.Due != b.Due ? a.Due.CompareTo(b.Due) : string.Compare(a.Row.Item.Title, b.Row.Item.Title, StringComparison.CurrentCultureIgnoreCase));
        var items = late.Take(Tidy.Max).Select(x =>
        {
            var (o, due) = x;
            var turn = TodayPlan.Turn(o.Item, book, today);
            var person = turn.Id ?? (o.Item.Household ? null : o.Owner);
            var days = today.DayNumber - due.DayNumber;
            return new TidyItem(o.Item.Id, o.Item.Title, due, days, TidyBlocks.Of(days, o.Item.Rule is not null), o.AreaId, o.Item.AreaName,
                person, turn.Name ?? (person is null ? null : o.OwnerName), of[o.Item.Id].ToArray(), o.Item.Rule is not null, o.Item.Google, o.Note, o.Item.Rule, o.Item.AreaIcon, o.Item.Household, !o.Item.Household && o.Owner != user);
        }).ToArray();
        return new TidyList(today, TidyBlocks.NextMonday(today), items, late.Count > Tidy.Max || open.Items.Count > ReadToday.Cap, [.. areas.Items]);
    }
}

/// <summary>What the services of "Aufräumen" share.</summary>
internal static class Tidy
{
    public const int Max = 500;

    /// <summary>The live stream of the list row that says how far Google is, its region and the topic of a person (<see cref="Base.Ui.LiveRegion"/>).</summary>
    public const string Stream = "/api/live/tidy", Region = "tidy";

    public static string Topic(Guid user) => "tidy:" + user.ToString("D");

    /// <summary>The items "Aufräumen" is about, of the alias <c>i</c>: the open top-level ones of the column "Überfällig" (not paused, no project: its next step stands for it there, and steps stay out). Whether one is overdue is <see cref="TodayPlan.Due"/>'s word.</summary>
    public const string Candidates = "i.parent_id is null and i.state = 'open' and not i.paused and i.holds is distinct from 'project' and not exists (select 1 from area ra where ra.id = i.area_id and ra.resting)";

    /// <summary>Whether a change of the item (a column or parameter) goes to Google for the person <c>$1</c>: it has an open task there or one is on its way.</summary>
    public static string GoesToGoogle(string item) => $"""
        (not exists (select 1 from google_link g where g.item_id = {item} and g.closed_at is not null)
         and (exists (select 1 from google_link g where g.item_id = {item} and g.user_id = $1) or exists (select 1 from google_outbox o where o.item_id = {item} and o.user_id = $1 and o.op = 'upsert')))
        """;

    public static async ValueTask<int> GoogleCountAsync(SqlTx tx, Guid user, Guid[] items, CancellationToken ct) =>
        items.Length == 0 ? 0 : (await tx.QueryAsync($"select count(*)::int from unnest($2::uuid[]) x(id) where {GoesToGoogle("x.id")}", r => r.GetInt32(0), ct, user, items))[0];

    /// <summary>The person's next sync run is due at once, as "Sync now" does; in the caller's transaction, so the run sees what was queued.</summary>
    public static async ValueTask SyncSoonAsync(SqlTx tx, Guid user, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update google_sync set next_sync_at = least(next_sync_at, $2) where user_id = $1", ct, user, now);
}
