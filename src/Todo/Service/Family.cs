using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>The people of the household: active accounts that hold todo's role admin or member (both are adults), by name. They are who an item can be shared with, given to, or rotate among.</summary>
[Tool]
public sealed class ListPeople : Service<None, PersonRow[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<PersonRow[]>> Run(Call<None> c) =>
        (await c.Sql.QueryAsync($"select u.id, u.name from users u where {Family.Person} order by lower(u.name), u.id",
            r => new PersonRow(r.GetGuid(0), r.GetString(1)), c.Ct)).ToArray();
}

/// <summary>A person of the household with what the family page shows: the role, and how many items they ticked off since the first of this month (only items the reader sees, DATA-03).</summary>
public sealed record FamilyRow(Guid Id, string Name, bool Admin, int DoneThisMonth);

/// <summary>The people of the household with their role and what they did this month (the family page); the month is the reader's own.</summary>
[NoTool("the family page shows it; an agent reads the people through ListPeople")]
public sealed class ListFamily(Zones zones, TimeProvider time) : Service<None, FamilyRow[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<FamilyRow[]>> Run(Call<None> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var first = new DateOnly(today.Year, today.Month, 1);
        return (await c.Sql.QueryAsync($"""
            select u.id, u.name, 'admin' = any(u.roles),
                   (select count(*)::int from completion k join item i on i.id = k.item_id where k.done_by = u.id and k.done_on >= $2 and {Visible.Item})
            from users u where {Family.Person} order by lower(u.name), u.id
            """, r => new FamilyRow(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetInt32(3)), c.Ct, c.UserId, first)).ToArray();
    }
}

/// <param name="UserIds">Everybody the item is shared with after this call (the owner is never in it); the people not named any more lose the item.</param>
public sealed record SharingInput(Guid ItemId, int Version, Guid[] UserIds);

/// <summary>
/// Sets who a private item is shared with. Only its owner (a person it is shared with gets 403, another person 404, a household item 400); the people must be persons of the household. The version is the one the writer read: another one is 409 (item.changed).
/// Whoever loses the item also loses it as assignee and from its rotation (never their completions). The item's version grows.
/// </summary>
[NoTool("giving a person the rights to an item stays with its owner on the page; an AI only takes people away, with unshare_item")]
public sealed class SaveSharing : Service<SharingInput, None>
{
    public const int Max = 50;

    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(SharingInput input)
    {
        var v = new Validator();
        if (input.UserIds is null || input.UserIds.Length > Max) v.Fail("share", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<SharingInput> c)
    {
        var found = await Family.LockAsync(c.Tx, c.UserId, c.In.ItemId, c.Ct);
        if (found is null) return Error.NotFound();
        if (found.Owner is null) return Error.Invalid("sharing.household", "A household item is everybody's already; only a private item has a sharing.");
        if (found.Owner != c.UserId) return Error.Forbidden("sharing.owner_only", "Only the owner changes who a private item is shared with.");
        if (found.Version != c.In.Version) return Family.Changed;
        if (await Family.ApplySharingAsync(c.Tx, c.UserId, c.In.ItemId, c.In.UserIds, c.Ct) is { } problem) return problem;
        await c.Tx.ExecAsync("update item set version = version + 1, updated_at = now() where id = $1", c.Ct, c.In.ItemId);
        return new None();
    }
}

/// <param name="UserIds">The people who lose the item (at most <see cref="SaveSharing.Max"/>); a person it is not shared with is left alone.</param>
public sealed record UnshareInput(Guid ItemId, int Version, Guid[] UserIds);

/// <summary>
/// Stops sharing a private item with some people: the AI's way to take people away, never to add one (giving a person the item stays with its owner on the page, <see cref="SaveSharing"/>). Only the owner (a person it is shared with gets 403,
/// another person 404, a household item 400). Whoever loses the item also loses it as assignee and from its rotation (never their completions). The version is the one the writer read (409 otherwise); it grows.
/// </summary>
[Tool]
public sealed class UnshareItem : ToolWrite<UnshareInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override Error? Validate(UnshareInput input)
    {
        var v = new Validator();
        if (input.UserIds is null || input.UserIds.Length == 0 || input.UserIds.Length > SaveSharing.Max) v.Fail("userIds", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Write(Call<UnshareInput> c)
    {
        var found = await Family.LockAsync(c.Tx, c.UserId, c.In.ItemId, c.Ct);
        if (found is null) return Error.NotFound();
        if (found.Owner is null) return Error.Invalid("sharing.household", "A household item is everybody's already; only a private item has a sharing.");
        if (found.Owner != c.UserId) return Error.Forbidden("sharing.owner_only", "Only the owner changes who a private item is shared with.");
        if (found.Version != c.In.Version) return Family.Changed;
        var gone = (await c.Tx.QueryAsync("delete from item_share where item_id = $1 and user_id = any($2) returning user_id", r => r.GetGuid(0), c.Ct, c.In.ItemId, c.In.UserIds)).ToArray();
        if (gone.Length > 0)
        {
            await c.Tx.ExecAsync("update item set assignee_id = null where id = $1 and assignee_id = any($2)", c.Ct, c.In.ItemId, gone);
            await c.Tx.ExecAsync("delete from item_rotation where item_id = $1 and user_id = any($2)", c.Ct, c.In.ItemId, gone);
        }
        await c.Tx.ExecAsync("update item set version = version + 1, updated_at = now() where id = $1", c.Ct, c.In.ItemId);
        return new None();
    }
}

/// <param name="AssigneeId">The one person it is given to, or null.</param>
/// <param name="Rotation">The people of the rotation in their fixed order (at least two), or empty; not together with an assignee.</param>
public sealed record AssignmentInput(Guid ItemId, int Version, Guid? AssigneeId, Guid[] Rotation);

/// <summary>
/// Gives an item to one person, or makes it a rotating chore among people (their order is the order given), or gives it to nobody in particular. Anybody who sees the item may do it. A private
/// item can be given only to its owner and the people it is shared with; a rotation needs a chore. The version is the one the writer read: another one is 409 (item.changed). The item's version grows.
/// </summary>
[NoTool("the page's one form for who an item is given to; an AI gives items with assign_items, or add_item and update_item")]
public sealed class SaveAssignment : Service<AssignmentInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(AssignmentInput input)
    {
        if (input.Rotation is not null && input.Rotation.Length <= SaveSharing.Max) return Who.Check(input.AssigneeId, input.Rotation, chore: true);
        var v = new Validator();
        v.Fail("rota", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<AssignmentInput> c)
    {
        var found = await Family.LockAsync(c.Tx, c.UserId, c.In.ItemId, c.Ct);
        if (found is null) return Error.NotFound();
        if (found.Version != c.In.Version) return Family.Changed;
        if (await Family.ApplyAssignmentAsync(c.Tx, c.In.ItemId, found.Owner, found.Chore, c.In.AssigneeId, c.In.Rotation, c.Ct) is { } problem) return problem;
        await c.Tx.ExecAsync("update item set version = version + 1, updated_at = now() where id = $1", c.Ct, c.In.ItemId);
        return new None();
    }
}

/// <summary>The spans that have not ended and the caller's today (the day a new span starts on).</summary>
public sealed record AwayList(AwayRow[] Spans, DateOnly Today);

/// <summary>Everybody who is away now or will be (a span that has not ended), the soonest first, with their names. Any adult sees them.</summary>
[Tool]
public sealed class ListAway(Zones zones, TimeProvider time) : Service<None, AwayList>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<AwayList>> Run(Call<None> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var rows = await c.Sql.QueryAsync("""
            select a.id, a.user_id, u.name, a.from_on, a.to_on from person_away a join users u on u.id = a.user_id
            where a.to_on >= $1 order by a.from_on, lower(u.name), a.id limit 200
            """, r => new AwayRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetFieldValue<DateOnly>(4)), c.Ct, today);
        return new AwayList(rows.ToArray(), today);
    }
}

/// <summary>A person is away from <see cref="From"/> to <see cref="To"/>, both days included.</summary>
public sealed record AwayInput(Guid UserId, DateOnly From, DateOnly To);

/// <summary>
/// Marks a person away (any adult may mark any adult: one household, trust between adults). The span must not have ended and is at most a year; the person must be a person of the household. Overlapping
/// spans are allowed (they add up).
/// </summary>
[Tool]
public sealed class SaveAway(Zones zones, TimeProvider time) : ToolWrite<AwayInput, Guid>
{
    public const int MaxDays = 366;

    public override ServiceInfo Info => new(Op.Write, "items.write") { Undo = typeof(DeleteAway), GoesOut = false };

    protected override Error? Validate(AwayInput input)
    {
        var v = new Validator();
        if (input.UserId == Guid.Empty) v.Fail("user", Validator.Required);
        if (input.To < input.From || input.To.DayNumber - input.From.DayNumber >= MaxDays) v.Fail("to", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Write(Call<AwayInput> c)
    {
        if (c.In.To < Days.Today(zones, c.Caller, time)) return new Error(ErrorKind.Invalid, "invalid", "That span is over already.", new Dictionary<string, string> { ["to"] = Validator.OutOfRange });
        if (!await Family.AllPeopleAsync(c.Tx, [c.In.UserId], c.Ct)) return Family.NotAPerson("user");
        var made = Ids.New();
        await c.Tx.ExecAsync("insert into person_away (id, user_id, from_on, to_on) values ($1, $2, $3, $4)", c.Ct, made, c.In.UserId, c.In.From, c.In.To);
        return made;
    }
}

/// <summary>Takes an away span back (any adult may). 404 for an id that is none.</summary>
[Tool]
public sealed class DeleteAway : ToolWrite<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Write(Call<Guid> c) =>
        await c.Tx.ExecAsync("delete from person_away where id = $1", c.Ct, c.In) == 1 ? new None() : Error.NotFound();
}

/// <summary>What the family services share (SVC-01: logic takes the transaction).</summary>
internal static class Family
{
    /// <summary>A person of the household, for the alias <c>u</c>: active, their access not ended (AUTH-14), and holding todo's role admin or member.</summary>
    public const string Person = "u.state = 'active' and u.hub_ended_at is null and u.roles && array['admin', 'member']::text[]";

    /// <summary>A visible TOP item locked (a line or a step is changed only through the line services: it is "not found" here) for an assignment or a sharing: who owns it (null: the household's), whether it is a chore, and its version.</summary>
    public sealed record Found(Guid? Owner, bool Chore, int Version);

    public static Error Changed => Error.Conflict("item.changed", "The item changed meanwhile.");

    public static async ValueTask<Found?> LockAsync(SqlTx tx, Guid me, Guid id, CancellationToken ct)
    {
        var rows = await tx.QueryAsync($"select i.owner_id, i.rule_kind is not null, i.version from item i where {Visible.Item} and i.parent_id is null and i.id = $2 for update",
            r => new Found(r.IsDBNull(0) ? null : r.GetGuid(0), r.GetBoolean(1), r.GetInt32(2)), ct, me, id);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>Is every one of <paramref name="ids"/> a person of the household?</summary>
    public static async ValueTask<bool> AllPeopleAsync(SqlTx tx, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return true;
        var distinct = ids.Distinct().ToArray();
        var n = await tx.QueryAsync($"select count(*)::int from users u where u.id = any($1) and {Person}", r => r.GetInt32(0), ct, distinct);
        return n[0] == distinct.Length;
    }

    /// <summary>
    /// Sets the people a private item is shared with (the caller has locked the item and is its owner; the owner is never in the list): the people must be persons; whoever loses the item loses it as
    /// assignee and from its rotation. Null: fine; else the error (field <c>share</c>). Does not touch the item's version.
    /// </summary>
    public static async ValueTask<Error?> ApplySharingAsync(SqlTx tx, Guid owner, Guid item, Guid[] userIds, CancellationToken ct)
    {
        var ids = userIds.Where(u => u != owner).Distinct().ToArray();
        if (!await AllPeopleAsync(tx, ids, ct)) return NotAPerson("share");
        var removed = await tx.QueryAsync("delete from item_share where item_id = $1 and not (user_id = any($2)) returning user_id", r => r.GetGuid(0), ct, item, ids);
        if (ids.Length > 0) await tx.ExecAsync("insert into item_share (item_id, user_id) select $1, u from unnest($2::uuid[]) u on conflict do nothing", ct, item, ids);
        if (removed.Count > 0)
        {
            var gone = removed.ToArray();
            await tx.ExecAsync("update item set assignee_id = null where id = $1 and assignee_id = any($2)", ct, item, gone);
            await tx.ExecAsync("delete from item_rotation where item_id = $1 and user_id = any($2)", ct, item, gone);
        }
        return null;
    }

    /// <summary>
    /// Sets who an item is given to, or its rotation (the caller has locked the item; <paramref name="owner"/> is null for a household item). The shape (one person or two or more, a chore, never both) and the
    /// people (persons of the household; for a private item its owner and the people it is shared with) are checked. Null: fine; else the error (field <c>assignee</c> or <c>rota</c>). Does not touch the version.
    /// </summary>
    public static async ValueTask<Error?> ApplyAssignmentAsync(SqlTx tx, Guid item, Guid? owner, bool chore, Guid? assignee, Guid[] rota, CancellationToken ct)
    {
        if (Who.Check(assignee, rota, chore) is { } shape) return shape;
        var named = rota.Length > 0 ? rota : assignee is { } a ? [a] : [];
        var field = rota.Length > 0 ? "rota" : "assignee";
        if (!await AllPeopleAsync(tx, named, ct)) return NotAPerson(field);
        if (owner is not null)
        {
            var shared = await tx.QueryAsync("select user_id from item_share where item_id = $1", r => r.GetGuid(0), ct, item);
            foreach (var person in named)
                if (!Who.MayHave(owner, shared, person)) return NotAPerson(field);
        }
        await tx.ExecAsync("update item set assignee_id = $2 where id = $1", ct, item, assignee);
        await tx.ExecAsync("delete from item_rotation where item_id = $1", ct, item);
        if (rota.Length > 0)
            await tx.ExecAsync("insert into item_rotation (item_id, user_id, sort) select $1, u, (n - 1)::int from unnest($2::uuid[]) with ordinality as t(u, n)", ct, item, rota);
        return null;
    }

    public static Error NotAPerson(string field) => new(ErrorKind.Invalid, "invalid", "That is not a person who may have this item.", new Dictionary<string, string> { [field] = Validator.NotValid });
}

/// <summary>One rotating chore for the family page: who is next today, who did it last and when, and who would be next if they were not away (null when nobody is skipped).</summary>
public sealed record RotationRow(Guid ItemId, string Title, string Next, string? LastBy, DateOnly? LastOn, string? SkippedName);

/// <summary>What the family page shows beside the people (the owner's mockup "People", 2026-12-09): the open rotating chores the reader sees, the person whose turn it is today and the last who did it. At most <see cref="Cap"/> chores.</summary>
[Tool]
public sealed class ReadRotations(Zones zones, TimeProvider time) : Service<None, RotationList>
{
    public const int Cap = 20;
    public override ServiceInfo Info => new(Op.Read, "items.read") { ForeignText = true };

    protected override async ValueTask<Result<RotationList>> Run(Call<None> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var seats = new Dictionary<Guid, List<Seat>>();
        var titles = new List<(Guid Id, string Title, string? LastBy, DateOnly? LastOn)>();
        var batch = c.Sql.Batch();         // one trip: the seats with the last completion, and who is away today
        var rows = batch.Add($"""
            select i.id, i.title, r.user_id, u.name, r.sort, (select count(*)::int from completion k where k.item_id = r.item_id and k.done_by = r.user_id),
                   l.name, l.done_on
            from item_rotation r join item i on i.id = r.item_id join users u on u.id = r.user_id
            left join lateral (select ku.name, k.done_on from completion k left join users ku on ku.id = k.done_by where k.item_id = i.id order by k.done_at desc limit 1) l on true
            where {Visible.Item} and {Family.Person} and i.parent_id is null and i.state = 'open' and not i.paused
            order by lower(i.title), i.id, r.sort limit {Cap * 12}
            """, r => (Id: r.GetGuid(0), Title: r.GetString(1), Seat: new Seat(r.GetGuid(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5)),
                LastBy: r.IsDBNull(6) ? null : r.GetString(6), LastOn: r.IsDBNull(7) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(7)), c.UserId);
        var away = batch.Add("select user_id, from_on, to_on from person_away where to_on >= $1 and from_on <= $1",
            r => new AwaySpan(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetFieldValue<DateOnly>(2)), today);
        await batch.RunAsync(c.Ct);
        foreach (var (id, title, seat, by, on) in rows.Items)
        {
            if (!seats.TryGetValue(id, out var list)) { seats[id] = list = []; titles.Add((id, title, by, on)); }
            list.Add(seat);
        }
        var result = new List<RotationRow>(titles.Count);
        foreach (var (id, title, by, on) in titles.Take(Cap))
        {
            var next = Rotation.Next(seats[id], away.Items, today);
            var plain = Rotation.Next(seats[id], [], today);
            if (next is null) continue;
            result.Add(new RotationRow(id, title, next.Name ?? "", by, on, plain is not null && plain.User != next.User ? plain.Name : null));
        }
        return new RotationList([.. result], today);
    }
}

public sealed record RotationList(RotationRow[] Rows, DateOnly Today);
