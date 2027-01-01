using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// The door calendar plans through (docs/ARCHITECTURE.md, section 9; SEC-07): <c>/api/v1</c>, open only to an app connected through the base's connect that holds the scope <see cref="Scope"/> ("plan"). The key is the base's own
/// (<see cref="ConnectedApps"/>: wrong keys counted per address, a taken-back key stops at once), and the scope is declared once in <see cref="TodoHost"/> with its text for the consent page. The person is never the key's: every call
/// names the hub's <c>sub</c> of the person it is about, and todo answers only for a person who signs in through the hub, is a person of the household and has switched "Plan my items in the calendar" on.
/// A later app that delivers items through this door holds another scope and checks it in its own services; this door's check is the scope of calendar.
/// </summary>
public static class PlanDoor
{
    public const string Scope = "plan";
    public const string Prefix = "/api/v1";

    /// <summary>The scope calendar asks for, with the text of the consent page (<c>connect.scope.plan</c> in the app's texts).</summary>
    public static ConnectScope ConnectScope { get; } = new(Scope, "connect.scope.plan");

    /// <summary>The door: a bearer key of a connected app with the scope. 16 KB is far more than any of its calls.</summary>
    public static ApiDoor Door { get; } = new(Prefix, ctx => ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, Scope), 16 * 1024);

    /// <summary>The person a call is about: an active person of the household who signs in through the hub as <paramref name="sub"/> and has the switch on. Null: none of those (a local account, an unknown sub, a switch that is off).</summary>
    internal const string PlannerSql = "select u.id from users u join person_plan pl on pl.user_id = u.id where u.hub_sub = $1 and " + Family.Person;
}

/// <param name="Since">The cursor of the last read, or none for a full read.</param>
public sealed record PlannableQuery(string? Since = null);

/// <summary>
/// An item to plan. <see cref="Occurrence"/> is the due day of the one open occurrence of a chore (<c>2026-12-07</c>), or <c>-</c> for a task and for a step: together with the id it is what progress is reported against.
/// <see cref="State"/> is <c>open</c> (plan it), and in a read since a cursor also <c>done</c>, <c>dropped</c>, <c>paused</c> or <c>waiting</c> (a step that is not the project's next, or whose project is closed, or an item that has become a project and is planned through its steps now): anything but <c>open</c> means stop planning it.
/// <see cref="DueTime"/> (<c>HH:mm</c>, an optional additive field, left out when none) is the time of day the person gave. <see cref="Project"/> is the title of the project a step belongs to. <see cref="Minutes"/> and <see cref="MinPartMinutes"/> are left out when the person gave none. Never a note.
/// </summary>
public sealed record PlanItem(
    Guid Id, string Occurrence, int Version, string Title, string? Project, string? Area, int? Minutes, int? MinPartMinutes, bool Splittable,
    DateOnly? DueOn, DateOnly? NotBefore, int Priority, string State, string? DueTime = null);

/// <summary>One person who plans with calendar, by the hub's <c>sub</c>, and what they see.</summary>
public sealed record PlanPerson(string Sub, PlanItem[] Items);

/// <summary>
/// The answer of <c>GET /api/v1/plannable</c>. <see cref="Full"/>: this is everything, drop what is not listed. Otherwise only what changed since the cursor: the items per person, and <see cref="Gone"/>, the ids that no longer exist.
/// <see cref="Cursor"/> is opaque and is sent back as <c>since</c>.
/// </summary>
public sealed record Plannable(string Cursor, bool Full, PlanPerson[] People, Guid[] Gone);

/// <summary>
/// What calendar plans: for each person who signs in through the hub here and has the switch on, their open items they see (the household's, their own private ones and the ones shared with them), the next open step of each open
/// project, never a note and never an item of another person's. <c>GET /api/v1/plannable?since=&lt;cursor&gt;</c>. Without <c>since</c> it is a full read; with a cursor only what changed. <c>410 cursor_expired</c> says read all: the cursor is too old, or
/// the people who plan have changed (the cursor holds a short fingerprint of them), or a sharing or an owner changed meanwhile (an item may have left a person without a row of its own). A change reads again at most 2000 items,
/// else the answer is a full read. The cursor trails the newest change by five seconds, so a transaction that had not committed yet is never skipped (what is read twice, calendar writes twice).
/// </summary>
[ServiceEndpoint("GET", PlanDoor.Prefix + "/plannable")]
public sealed class ReadPlannable : Service<PlannableQuery, Plannable>
{
    public const int Retained = 10_000;
    public const int MaxChanged = 2000;
    public const int MaxRows = 20_000;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    internal static readonly Error TooMany = new(ErrorKind.TooLarge, "plan.too_many", "There are too many items to hand over in one read.");

    internal static readonly Error Expired = new((ErrorKind)410, "cursor_expired", "The cursor is too old or the people who plan have changed: read everything again.");

    private static readonly string Joins = ItemSql.CallerJoins.Replace("$1", "u.id", StringComparison.Ordinal);

    // a step is waiting while its project is closed or paused, or an earlier step of it is open
    private const string Waiting = "(p.state <> 'open' or p.paused or exists (select 1 from item e where e.parent_id = i.parent_id and e.deleted_at is null and e.state = 'open' and (e.position, e.id) < (i.position, i.id)))";

    private static readonly string TopSql = $"""
        select {ItemSql.Columns}, i.min_part_minutes, i.splittable, i.not_before, i.priority, null::text, null::date, false, u.hub_sub
        from users u join person_plan pl on pl.user_id = u.id
        join item i on {Visible.ItemFor("u.id")} and i.parent_id is null
        {Joins}
        where u.hub_sub is not null and {Family.Person}
          and (($1::uuid[] is null and i.holds is distinct from 'project' and i.state = 'open' and not i.paused and {ItemSql.Awake()}) or i.id = any($1::uuid[]))
        order by u.hub_sub, i.id limit {MaxRows + 1}
        """;

    private static readonly string StepSql = $"""
        select {ItemSql.Columns}, i.min_part_minutes, i.splittable, coalesce(i.not_before, p.not_before), p.priority, p.title, p.due_on, {Waiting}, u.hub_sub
        from users u join person_plan pl on pl.user_id = u.id
        join item i on {Visible.ItemFor("u.id")} and i.parent_id is not null
        join item p on p.id = i.parent_id and p.holds = 'project'
        left join area a on a.id = p.area_id and (a.owner_id is null or a.owner_id = u.id)
        left join users au on au.id = p.assignee_id and au.state = 'active' and au.hub_ended_at is null and au.roles && array['admin', 'member']::text[]
        left join lateral (select max(k.done_on) filter (where k.source <> 'series') as last_done, max(k.due_on) as last_due from completion k where k.item_id = i.id) h on true
        where u.hub_sub is not null and {Family.Person}
          and (($1::uuid[] is null and i.state = 'open' and not {Waiting} and {ItemSql.Awake()}) or i.id = any($1::uuid[]) or i.parent_id = any($1::uuid[]))
        order by u.hub_sub, i.id limit {MaxRows + 1}
        """;

    /// <summary>A short fingerprint of who plans: the cursor of a read is only good while the same people plan.</summary>
    internal static string Epoch(IEnumerable<string> subs) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', subs))))[..12];

    protected override Error? Validate(PlannableQuery input) => input.Since is { Length: > 200 } ? Error.Invalid("invalid", "The cursor is not one of ours.") : null;

    protected override async ValueTask<Result<Plannable>> Run(Call<PlannableQuery> c)
    {
        long? since = null;
        string? epochSeen = null;
        if (!string.IsNullOrEmpty(c.In.Since))
        {
            if (!Cursor.TryDecode(c.In.Since, 3, out var parts) || parts[0] != "p1" || !long.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seq))
                return Error.Invalid("invalid", "The cursor is not one of ours.");
            since = seq;
            epochSeen = parts[2];
        }

        var first = c.Sql.Batch();
        var people = first.Add($"select u.id, u.hub_sub from users u join person_plan pl on pl.user_id = u.id where u.hub_sub is not null and {Family.Person} order by u.hub_sub",
            r => (Id: r.GetGuid(0), Sub: r.GetString(1)));
        var bounds = first.Add("select coalesce(max(seq), 0), coalesce(max(seq) filter (where at < least(clock_timestamp() - $1::interval, coalesce((select min(xact_start) from pg_stat_activity where backend_xid is not null and pid <> pg_backend_pid() and datname = current_database()), 'infinity'))), 0) from plan_change", r => (Newest: r.GetInt64(0), Settled: r.GetInt64(1)), Settle);
        var log = since is null ? null : first.Add("select item_id, reset from plan_change where seq > $1 order by seq limit " + (MaxChanged + 1), r => (Item: r.GetGuid(0), Reset: r.GetBoolean(1)), since.Value);
        await first.RunAsync(c.Ct);

        var epoch = Epoch(people.Items.Select(p => p.Sub));
        var (newest, settled) = bounds.Items[0];
        Guid[]? ids = null;
        if (since is { } s)
        {
            if (epochSeen != epoch || s > newest || s < newest - Retained || log!.Items.Any(l => l.Reset)) return Expired;
            if (log.Items.Count <= MaxChanged) ids = [.. log.Items.Select(l => l.Item).Distinct()];
        }
        var cursor = Cursor.Encode("p1", Math.Max(since ?? 0, settled).ToString(System.Globalization.CultureInfo.InvariantCulture), epoch);

        var byPerson = new Dictionary<string, List<PlanItem>>(StringComparer.Ordinal);
        foreach (var p in people.Items) byPerson[p.Sub] = [];
        if (people.Items.Count == 0) return new Plannable(cursor, ids is null, [], ids is null ? Array.Empty<Guid>() : await Missing(c, ids));

        var second = c.Sql.Batch();
        var top = second.Add(TopSql, r => Item(r, step: false), (object?)ids);
        var steps = second.Add(StepSql, r => Item(r, step: true), (object?)ids);
        var gone = ids is null ? null : second.Add("select x from unnest($1::uuid[]) x where not exists (select 1 from item i where i.id = x and i.deleted_at is null)", r => r.GetGuid(0), ids);
        await second.RunAsync(c.Ct);
        // more than the cap is never cut silently: a read that says "everything" must be everything
        if (top.Items.Count > MaxRows || steps.Items.Count > MaxRows) return TooMany;
        foreach (var (sub, item) in top.Items.Concat(steps.Items))
            if (byPerson.TryGetValue(sub, out var list)) list.Add(item);
        return new Plannable(cursor, ids is null, [.. people.Items.Select(p => new PlanPerson(p.Sub, [.. byPerson[p.Sub]]))], gone is null ? [] : [.. gone.Items]);
    }

    private static async Task<Guid[]> Missing(Call<PlannableQuery> c, Guid[] ids) =>
        [.. await c.Sql.QueryAsync("select x from unnest($1::uuid[]) x where not exists (select 1 from item i where i.id = x and i.deleted_at is null)", r => r.GetGuid(0), c.Ct, ids)];

    private static (string Sub, PlanItem Item) Item(Npgsql.NpgsqlDataReader r, bool step)
    {
        var w = ItemSql.Width;
        var row = ItemSql.Read(r);
        var project = r.IsDBNull(w + 4) ? null : r.GetString(w + 4);
        if (step) row = row with { DueOn = r.IsDBNull(w + 5) ? null : r.GetFieldValue<DateOnly>(w + 5) };
        var waiting = r.GetBoolean(w + 6);
        var due = TodayPlan.Due(row);
        // a project is never planned itself, only through its steps: a change read that finds an item that has become one says "waiting", so the calendar stops planning the old task
        var state = row.Holds == "project" ? "waiting" : row.State != "open" ? row.State : row.Paused ? "paused" : waiting ? "waiting" : "open";
        var item = new PlanItem(row.Id, row.Rule is not null && due is { } day ? Days.Text(day) : "-", row.Version, row.Title, project, row.AreaName, row.Minutes,
            r.IsDBNull(w) ? null : r.GetInt16(w), r.GetBoolean(w + 1), due, r.IsDBNull(w + 2) ? null : r.GetFieldValue<DateOnly>(w + 2), r.GetInt16(w + 3), state, row.Time?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        return (r.GetString(w + 7), item);
    }
}

/// <param name="Id">The item (from the address).</param>
/// <param name="Occurrence">The due day of the chore's open occurrence, or <c>-</c> (from the address).</param>
/// <param name="Sub">The hub's <c>sub</c> of the person the report is about.</param>
/// <param name="State"><c>planned</c>, <c>done</c>, <c>skipped</c> or <c>undone</c>.</param>
/// <param name="At">When it was done (done only; none means now). Not in the future, not more than a year back.</param>
/// <param name="Start">The start of the slot calendar planned the item into (<c>planned</c> only, together with <paramref name="End"/>).</param>
/// <param name="End">The end of that slot: after the start, at most 24 hours later, and the start within a year back and two years ahead.</param>
public sealed record ProgressInput(Guid Id, string Occurrence, string Sub, string State, DateTimeOffset? At = null, DateTimeOffset? Start = null, DateTimeOffset? End = null);

/// <param name="State">What todo holds now: <c>done</c> for a done report, <c>open</c> for an undone one that took the tick back, else what was reported.</param>
/// <param name="Changed">False when nothing was written: a <c>planned</c> with the same slot again, a <c>planned</c> or <c>skipped</c> with no slot to clear, a <c>done</c> that was already done (the first app to tick wins) and an <c>undone</c> with nothing of calendar's to take back.</param>
public sealed record ProgressAnswer(string State, bool Changed);

/// <summary>
/// Calendar reports progress of an item for a person: <c>PUT /api/v1/items/{id}/{occurrence|-}/progress</c> with <c>{sub, state, at}</c>. The person is found by their hub <c>sub</c> and must have the switch on (403 <c>plan.off</c> otherwise: a
/// local account, an unknown sub and a switch that is off say the same). The item is found as that person sees it, so an item of another person's is "not found" however it was guessed. <c>done</c> writes a completion with the source
/// <c>calendar</c> through the same rules as <see cref="Complete"/> (<see cref="Items.AddCompletionAsync"/>), done by that person; it is idempotent: a task that is done, or a chore whose occurrence was settled already (the next due day is later), answers
/// <c>changed: false</c> and writes nothing, so the first app to tick it off wins and a report sent twice makes one completion. A chore's occurrence must be the one that is open now (an earlier one is settled, a later one is 400
/// <c>occurrence.unknown</c>). <c>planned</c> with <c>start</c> and <c>end</c> stores the slot (one per item, occurrence and person, <c>plan_slot</c>: only the span, so todo can show "im Kalender") or replaces it; the same span again is
/// <c>changed: false</c>. <c>planned</c> without a span and <c>skipped</c> clear it. A done item, a new due day, the bin and a dropped item clear it too (the triggers of migration 018, in the transaction of that change). <c>undone</c> takes back exactly
/// the completion that calendar's <c>done</c> wrote for that person and occurrence (source <c>calendar</c>), only while it is the newest completion of the item (else 409 <c>item.changed</c>): it goes to the completion trash like any removal, and the answer is
/// <c>{state: open, changed: true}</c>; with none of calendar's to take back it is <c>changed: false</c>.
/// </summary>
[ServiceEndpoint("PUT", PlanDoor.Prefix + "/items/{id}/{occurrence}/progress")]
public sealed class ReportProgress(Zones zones, TimeProvider time) : Service<ProgressInput, ProgressAnswer>
{
    public static readonly string[] States = ["planned", "done", "skipped", "undone"];

    /// <summary>The start of a slot may lie this far back and this far ahead of now.</summary>
    private static readonly TimeSpan Back = TimeSpan.FromDays(366), Ahead = TimeSpan.FromDays(731);

    public static readonly TimeSpan LongestSlot = TimeSpan.FromHours(24);

    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    private static readonly Error Off = Error.Forbidden("plan.off", "That person does not plan with the calendar here.");

    protected override Error? Validate(ProgressInput input)
    {
        var v = new Validator();
        if (input.Id == Guid.Empty) v.Fail("id", Validator.Required);
        if (input.Occurrence != "-" && Days.Parse(input.Occurrence) is null) v.Fail("occurrence", Validator.NotValid);
        v.Text("sub", input.Sub, 200);
        v.OneOf("state", input.State, States);
        // a span belongs to "planned" and comes whole: both ends, the start before the end, a slot of at most a day
        if (input.State == "planned" && (input.Start is not null || input.End is not null))
        {
            if (input.Start is null) v.Fail("start", Validator.Required);
            else if (input.End is null) v.Fail("end", Validator.Required);
            else if (input.End <= input.Start) v.Fail("end", Validator.OutOfRange);
            else if (input.End - input.Start > LongestSlot) v.Fail("end", Validator.OutOfRange);
        }
        else if (input.Start is not null || input.End is not null) v.Fail(input.Start is not null ? "start" : "end", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<ProgressAnswer>> Run(Call<ProgressInput> c)
    {
        var who = await c.Tx.QueryAsync(PlanDoor.PlannerSql, r => r.GetGuid(0), c.Ct, c.In.Sub);
        if (who.Count == 0) return Off;
        var person = who[0];

        if (c.In.State == "undone") return await Undone(c, person);
        if (c.In.State != "done") return await Planned(c, person);

        var now = time.GetUtcNow();
        var at = c.In.At ?? now;
        if (at > now.AddMinutes(5)) return Wrong("at", Validator.OutOfRange);
        if (at > now) at = now;
        var zone = await Items.ZoneOfAsync(c.Tx, zones, person, c.Ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var doneOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        if (doneOn.DayNumber < today.DayNumber - 365) return Wrong("at", Validator.OutOfRange);

        // a report for a day before today is an entry afterwards: settled as the history stood before that day, like the page's own (Complete)
        var later = doneOn != today;
        var item = await Items.LockAsync(c.Tx, person, c.In.Id, doneOn, later, c.Ct);
        if (item is null) return Error.NotFound();
        var (row, before) = item.Value;
        if (row.Holds == "project") return Error.Invalid("item.not_plannable", "A project is planned through its steps.");
        if (row.State == "dropped") return Error.Conflict("item.closed", "The item was dropped.");

        DateOnly? settles;
        if (row.Rule is { } rule && row.StartsOn is { } starts)
        {
            if (c.In.Occurrence == "-" || Days.Parse(c.In.Occurrence) is not { } occurrence) return Wrong("occurrence", Validator.Required);
            if (row.Paused) return Error.Conflict("item.paused", "The item is paused.");
            var current = Recurrence.Next(rule, starts, row.LastDoneOn, row.LastDueOn);
            if (occurrence < current) return new ProgressAnswer("done", false);          // settled already: the first app to tick wins
            if (occurrence > current) return Error.Invalid("occurrence.unknown", "That occurrence is not the open one.");
            settles = later ? (doneOn < starts ? null : Recurrence.Next(rule, starts, before.Done, before.Due)) : current;
        }
        else
        {
            if (c.In.Occurrence != "-") return Wrong("occurrence", Validator.NotValid);
            if (row.State == "done") return new ProgressAnswer("done", false);
            settles = row.DueOn;
        }
        // a step is reported only while it is the one to do: its project open and not paused, and no earlier step open (what the read calls "waiting")
        var project = await c.Tx.QueryAsync("""
            select p.state, p.paused, exists (select 1 from item e where e.parent_id = i.parent_id and e.deleted_at is null and e.state = 'open' and (e.position, e.id) < (i.position, i.id))
            from item i join item p on p.id = i.parent_id and p.holds = 'project' where i.id = $1
            """, r => (State: r.GetString(0), Paused: r.GetBoolean(1), Earlier: r.GetBoolean(2)), c.Ct, c.In.Id);
        if (project.Count > 0)
        {
            if (project[0].State != "open") return Error.Conflict("item.closed", "The project is closed.");
            if (project[0].Paused) return Error.Conflict("item.paused", "The project is paused.");
            if (project[0].Earlier) return Error.Conflict("item.waiting", "An earlier step of the project is still open.");
        }
        if (await Items.AddCompletionAsync(c.Tx, person, c.In.Id, Ids.New(), doneOn, at, now, settles, "calendar", c.Ct) is { } refused) return refused;
        return new ProgressAnswer("done", true);
    }

    /// <summary>
    /// <c>planned</c> and <c>skipped</c>: the item must be one the person sees (a guessed id is "not found"). With a span the slot is stored or replaced, only for the open occurrence of an open item; without one (and for skipped)
    /// it is cleared. <c>changed</c> says whether a row was written or removed.
    /// </summary>
    private async ValueTask<Result<ProgressAnswer>> Planned(Call<ProgressInput> c, Guid person)
    {
        var state = c.In.State;
        var seen = await c.Tx.QueryAsync($"select 1 from item i where {Visible.Item} and i.id = $2", r => r.GetInt32(0), c.Ct, person, c.In.Id);
        if (seen.Count == 0) return Error.NotFound();
        if (c.In.Start is not { } start || c.In.End is not { } end || state != "planned")
            return new ProgressAnswer(state, await c.Tx.ExecAsync("delete from plan_slot where item_id = $1 and occurrence = $2 and user_id = $3", c.Ct, c.In.Id, c.In.Occurrence, person) > 0);

        var now = time.GetUtcNow();
        if (start < now - Back || start > now + Ahead) return Wrong("start", Validator.OutOfRange);
        var item = await Items.LockAsync(c.Tx, person, c.In.Id, DateOnly.FromDateTime(now.UtcDateTime), false, c.Ct);
        if (item is null) return Error.NotFound();
        var row = item.Value.Row;
        if (row.Holds == "project") return Error.Invalid("item.not_plannable", "A project is planned through its steps.");
        if (row.State != "open" || row.Paused) return new ProgressAnswer(state, false);        // nothing to show for an item that is done, dropped or paused
        if (row.Rule is { } rule && row.StartsOn is { } starts)
        {
            if (c.In.Occurrence == "-" || Days.Parse(c.In.Occurrence) is not { } occurrence) return Wrong("occurrence", Validator.Required);
            var current = Recurrence.Next(rule, starts, row.LastDoneOn, row.LastDueOn);
            if (occurrence < current) return new ProgressAnswer(state, false);                   // settled already
            if (occurrence > current) return Error.Invalid("occurrence.unknown", "That occurrence is not the open one.");
        }
        else if (c.In.Occurrence != "-") return Wrong("occurrence", Validator.NotValid);
        // the same span again changes nothing (the update is filtered, so no row comes back)
        var written = await c.Tx.QueryAsync("""
            insert into plan_slot (item_id, occurrence, user_id, start_at, end_at) values ($1, $2, $3, $4, $5)
            on conflict (item_id, occurrence, user_id) do update set start_at = excluded.start_at, end_at = excluded.end_at, updated_at = now()
            where (plan_slot.start_at, plan_slot.end_at) is distinct from (excluded.start_at, excluded.end_at) returning 1
            """, r => r.GetInt32(0), c.Ct, c.In.Id, c.In.Occurrence, person, start.ToUniversalTime(), end.ToUniversalTime());
        return new ProgressAnswer(state, written.Count > 0);
    }

    /// <summary>
    /// <c>undone</c>: takes back the completion calendar's <c>done</c> wrote for this person and occurrence (source <c>calendar</c>), only while it is the newest completion of the item; a newer one (a tick of the page, another day done)
    /// makes it 409 <c>item.changed</c>. A tick of the page, or of another person, is never removed: with none of calendar's own for this person and occurrence the answer is <c>changed: false</c>.
    /// </summary>
    private async ValueTask<Result<ProgressAnswer>> Undone(Call<ProgressInput> c, Guid person)
    {
        var item = await Items.LockAsync(c.Tx, person, c.In.Id, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime), false, c.Ct);
        if (item is null) return Error.NotFound();
        var row = item.Value.Row;
        var chore = row.Rule is not null && row.StartsOn is not null;
        if (chore ? (c.In.Occurrence == "-" || Days.Parse(c.In.Occurrence) is null) : c.In.Occurrence != "-") return Wrong("occurrence", chore ? Validator.Required : Validator.NotValid);
        var newest = await c.Tx.QueryAsync("""
            select id, done_by, source, due_on from completion where item_id = $1 order by done_at desc, entered_at desc, id desc limit 1
            """, r => (Id: r.GetGuid(0), By: r.GetGuid(1), Source: r.GetString(2), Due: r.IsDBNull(3) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(3)), c.Ct, c.In.Id);
        var mine = await c.Tx.QueryAsync("""
            select 1 from completion where item_id = $1 and done_by = $2 and source = 'calendar' and ($3::date is null or due_on = $3)
            """, r => r.GetInt32(0), c.Ct, c.In.Id, person, chore ? Days.Parse(c.In.Occurrence) : null);
        var held = new ProgressAnswer(row.State == "done" ? "done" : "open", false);
        if (mine.Count == 0) return held;
        var last = newest[0];
        if (last.By != person || last.Source != "calendar" || (chore && last.Due != Days.Parse(c.In.Occurrence))) return Error.Conflict("item.changed", "The item changed meanwhile.");
        if (await Items.TakeCompletionAsync(c.Tx, person, last.Id, c.Ct) is null) return held;
        return new ProgressAnswer("open", true);
    }

    private static Error Wrong(string field, string code) => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = code });
}

/// <param name="Sub">The hub's <c>sub</c> of the person the task is for.</param>
/// <param name="Ref">The calling app's own reference of the task (calendar's id): the same reference again is the same item.</param>
/// <param name="Title">1 to 200 characters after trimming.</param>
/// <param name="DueOn">A day, <c>yyyy-MM-dd</c>, or none.</param>
/// <param name="DueTime">A time of day, <c>HH:mm</c>, or none.</param>
/// <param name="Minutes">The size in minutes (the item's own limit, 1 to 600), or none.</param>
/// <param name="Note">Up to the item's own limit of a note (2000), or none.</param>
public sealed record DeliverInput(string Sub, string Ref, string Title, string? DueOn = null, string? DueTime = null, int? Minutes = null, string? Note = null);

/// <param name="Id">The item.</param>
/// <param name="Version">Its version now.</param>
/// <param name="Created">True for the call that made the item, false for a repeat (the door of the base always answers 200, so this is what tells the two apart).</param>
public sealed record Delivered(Guid Id, int Version, bool Created);

/// <summary>
/// A task sent from calendar into one person's list: <c>POST /api/v1/items</c> with <c>{sub, ref, title, dueOn?, dueTime?, minutes?, note?}</c>. The person is found like in <see cref="ReportProgress"/> (the hub's <c>sub</c>, a person of the household, the switch on),
/// but anything else is a plain 404: nothing says whether a person exists. The item is made by the one insert of items (<see cref="Items.InsertAsync"/>): private to that person, without an area, a one-off task, so it lands in the Eingang (and
/// shows in the next read of plannable like any new item: the triggers log it). It is idempotent by (the calling app, <c>ref</c>): the row in <c>delivered</c> maps them to the item; a repeat answers the same item with <c>created: false</c> and changes nothing
/// (a repeat for another person's <c>sub</c> is 409 <c>ref.taken</c>, so an item is never shown to anybody it was not made for). One transaction; two equal calls at once take the same advisory lock, so one makes the item and the other finds it.
/// </summary>
[ServiceEndpoint("POST", PlanDoor.Prefix + "/items")]
public sealed class CreateFromCalendar(IHttpContextAccessor http) : Service<DeliverInput, Delivered>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    internal static readonly Error Taken = Error.Conflict("ref.taken", "That reference was delivered for another person.");

    protected override Error? Validate(DeliverInput input) => Check(input, out _);

    private static Error? Check(DeliverInput input, out ItemInput item)
    {
        var v = new Validator();
        v.Text("sub", input.Sub, 200);
        v.Text("ref", input.Ref, 100);
        var title = v.Text("title", input.Title, 200);
        var note = v.OptionalText("note", input.Note, 2000, multiline: true);
        DateOnly? due = null;
        if (input.DueOn is not null) { due = Days.Parse(input.DueOn); if (due is null) v.Fail("dueOn", Validator.NotValid); }
        TimeOnly? time = null;
        if (input.DueTime is not null)
        {
            if (TimeOnly.TryParseExact(input.DueTime, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t)) time = t;
            else v.Fail("dueTime", Validator.NotValid);
        }
        if (input.Minutes is { } m && (m < 1 || m > 600)) v.Fail("minutes", Validator.OutOfRange);
        // private (owner = the person), no area, a one-off task
        item = new ItemInput(null, 0, title, note, false, null, "once", null, null, 0, null, due, input.Minutes, DueTime: time);
        return v.Error ?? item.Check();
    }

    protected override async ValueTask<Result<Delivered>> Run(Call<DeliverInput> c)
    {
        // the app as the door knows it: the key that passed the check (never a value of the body)
        if (http.HttpContext is not { } ctx || ConnectedApps.Current(ctx) is not { } app) return Error.Unauthorized();
        var who = await c.Tx.QueryAsync(PlanDoor.PlannerSql, r => r.GetGuid(0), c.Ct, c.In.Sub);
        if (who.Count == 0) return Error.NotFound();
        var person = who[0];
        var reference = c.In.Ref.Trim();

        // two equal calls at once: the second waits here until the first has committed, then finds its item
        await c.Tx.ExecAsync("select pg_advisory_xact_lock(hashtextextended($1 || ':' || $2, 0))", c.Ct, app.Id.ToString("N"), reference);
        var known = await c.Tx.QueryAsync("select i.id, i.version, i.created_by from delivered d join item i on i.id = d.item_id where d.app_id = $1 and d.ref = $2", r => (Id: r.GetGuid(0), Version: r.GetInt32(1), By: r.GetGuid(2)), c.Ct, app.Id, reference);
        if (known.Count > 0) return known[0].By == person ? new Delivered(known[0].Id, known[0].Version, false) : Taken;

        Check(c.In, out var input);
        var made = await Items.InsertAsync(c.Tx, person, input, null, c.Ct);
        // the lock makes a conflict impossible here; the key is the backstop (a conflict is an error and rolls the item back, never a second item)
        await c.Tx.ExecAsync("insert into delivered (app_id, ref, item_id) values ($1, $2, $3)", c.Ct, app.Id, reference, made);
        var version = await c.Tx.QueryAsync("select version from item where id = $1", r => r.GetInt32(0), c.Ct, made);
        return new Delivered(made, version[0], true);
    }
}
