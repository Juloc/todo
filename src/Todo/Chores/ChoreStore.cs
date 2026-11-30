using Base.Core;
using Base.Data;
using Npgsql;

namespace Todo.Chores;

/// <summary>A chore as stored, with what its history says up to the asking day (last day done, last day settled, counts).</summary>
public sealed record ChoreRow(
    Guid Id, string Name, string Note, Guid? AreaId, string? AreaName, string? AreaIcon, int? AreaCat,
    Rule Rule, DateOnly StartsOn, bool Paused, int? Minutes, int Version,
    DateOnly? LastDoneOn, DateOnly? LastDueOn, int Count30, int Count90, int Count365, int Total);

public sealed record Completion(Guid Id, DateOnly DoneOn, DateTimeOffset DoneAt, DateTimeOffset EnteredAt, DateOnly? DueOn, string Source, string Note);

public enum Change { Done, NotFound, Stale }

public sealed record ChoreInput(string Name, string Note, Guid? AreaId, Rule Rule, DateOnly StartsOn, bool Paused, int? Minutes);

/// <summary>
/// The chores of a person and their history. Every statement names the owner (DATA-03): a chore is read and changed only with its
/// <c>user_id</c>, a completion only through a chore of that person. What belongs together runs in one transaction (DATA-01).
/// </summary>
public sealed class ChoreStore(NpgsqlDataSource db)
{
    // $1 the person, $2 today (the person's local day)
    private const string Select =
        """
        select c.id, c.name, c.note, c.area_id, a.name, a.icon, a.cat,
               c.rule_kind, c.rule_n, c.rule_unit, c.rule_days, c.starts_on, c.paused, c.minutes, c.version,
               h.last_done, h.last_due, coalesce(h.c30, 0), coalesce(h.c90, 0), coalesce(h.c365, 0), coalesce(h.total, 0)
        from chore c
        left join area a on a.id = c.area_id and a.user_id = c.user_id
        left join lateral (
          select max(done_on) as last_done, max(due_on) as last_due,
                 count(*) filter (where done_on > $2::date - 30 and done_on <= $2::date)::int as c30,
                 count(*) filter (where done_on > $2::date - 90 and done_on <= $2::date)::int as c90,
                 count(*) filter (where done_on > $2::date - 365 and done_on <= $2::date)::int as c365,
                 count(*)::int as total
          from completion k where k.chore_id = c.id
        ) h on true
        where c.user_id = $1
        """;

    private static ChoreRow Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.TextOrNull(4), r.TextOrNull(5), r.IsDBNull(6) ? null : r.GetInt16(6),
        new Rule(r.GetString(7), r.GetInt16(8), r.GetString(9), r.GetInt16(10)), r.GetFieldValue<DateOnly>(11), r.GetBoolean(12),
        r.IsDBNull(13) ? null : r.GetInt16(13), r.GetInt32(14),
        r.IsDBNull(15) ? null : r.GetFieldValue<DateOnly>(15), r.IsDBNull(16) ? null : r.GetFieldValue<DateOnly>(16),
        r.GetInt32(17), r.GetInt32(18), r.GetInt32(19), r.GetInt32(20));

    private static Completion ReadCompletion(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.Time(2), r.Time(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4), r.GetString(5), r.GetString(6));

    /// <summary>Every chore of the person (a person has tens, the due list needs all of them to work out what is due).</summary>
    public Task<List<ChoreRow>> AllAsync(Guid userId, DateOnly today, CancellationToken ct = default) =>
        db.QueryAsync(Select + " order by lower(c.name), c.id", Read, ct, userId, today);

    /// <summary>A page by name (LIST-01): the cursor is the lower-case name and the id of the last row.</summary>
    public async Task<Page<ChoreRow>> PageAsync(Guid userId, DateOnly today, PageRequest page, Guid? areaId, CancellationToken ct = default)
    {
        string? afterName = null; Guid? afterId = null;
        if (Cursor.TryDecode(page.Cursor, 2, out var parts) && Guid.TryParse(parts[1], out var id)) { afterName = parts[0]; afterId = id; }
        var rows = await db.QueryAsync(
            Select + " and ($3::uuid is null or c.area_id = $3) and ($4::text is null or (lower(c.name), c.id) > ($4, $5::uuid)) order by lower(c.name), c.id limit $6",
            Read, ct, userId, today, areaId, afterName, afterId, page.Limit + 1);
        return Page<ChoreRow>.From(rows, page.Limit, c => Cursor.Encode(c.Name.ToLowerInvariant(), c.Id.ToString("N")));
    }

    public Task<ChoreRow?> FindAsync(Guid userId, Guid id, DateOnly today, CancellationToken ct = default) =>
        db.FirstAsync(Select + " and c.id = $3", Read, ct, userId, today, id);

    /// <summary>The days done of one chore (for the gap and the months), newest first, at most 2000.</summary>
    public Task<List<DateOnly>> DaysAsync(Guid userId, Guid choreId, CancellationToken ct = default) =>
        db.QueryAsync("select k.done_on from completion k join chore c on c.id = k.chore_id where c.user_id = $1 and k.chore_id = $2 order by k.done_on desc limit 2000",
            r => r.GetFieldValue<DateOnly>(0), ct, userId, choreId);

    /// <summary>The history of one chore, newest first, page by page after (done_on, done_at, id) of the last row.</summary>
    public async Task<Page<Completion>> CompletionsAsync(Guid userId, Guid choreId, PageRequest page, CancellationToken ct = default)
    {
        DateOnly? day = null; DateTimeOffset? at = null; Guid? id = null;
        if (Cursor.TryDecode(page.Cursor, 3, out var p) && DateOnly.TryParse(p[0], out var d) && DateTimeOffset.TryParse(p[1], out var t) && Guid.TryParse(p[2], out var i))
        { day = d; at = t; id = i; }
        var rows = await db.QueryAsync(
            """
            select k.id, k.done_on, k.done_at, k.entered_at, k.due_on, k.source, k.note
            from completion k join chore c on c.id = k.chore_id
            where c.user_id = $1 and k.chore_id = $2
              and ($3::date is null or (k.done_on, k.done_at, k.id) < ($3, $4::timestamptz, $5::uuid))
            order by k.done_on desc, k.done_at desc, k.id desc limit $6
            """, ReadCompletion, ct, userId, choreId, day, at, id, page.Limit + 1);
        return Page<Completion>.From(rows, page.Limit, k => Cursor.Encode(k.DoneOn.ToString("yyyy-MM-dd"), k.DoneAt.ToString("O"), k.Id.ToString("N")));
    }

    public Task<bool> AreaIsMineAsync(Guid userId, Guid areaId, CancellationToken ct = default) =>
        db.ScalarAsync<bool>("select exists (select 1 from area where user_id = $1 and id = $2)", ct, userId, areaId);

    public async Task<Guid> CreateAsync(Guid userId, ChoreInput c, CancellationToken ct = default)
    {
        var id = Ids.New();
        await db.ExecAsync(
            """
            insert into chore (id, user_id, area_id, name, note, rule_kind, rule_n, rule_unit, rule_days, starts_on, paused, minutes)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)
            """, ct, id, userId, c.AreaId, c.Name, c.Note, c.Rule.Kind, (short)c.Rule.N, c.Rule.Unit, (short)c.Rule.Days, c.StartsOn, c.Paused, c.Minutes is { } m ? (short?)m : null);
        return id;
    }

    /// <summary>Changes a chore when it still has <paramref name="version"/> (what the page showed): two devices never overwrite each other unseen.</summary>
    public async Task<Change> UpdateAsync(Guid userId, Guid id, int version, ChoreInput c, CancellationToken ct = default)
    {
        var n = await db.ExecAsync(
            """
            update chore set area_id = $3, name = $4, note = $5, rule_kind = $6, rule_n = $7, rule_unit = $8, rule_days = $9, starts_on = $10, paused = $11,
                   minutes = $12, version = version + 1, updated_at = now()
            where user_id = $1 and id = $2 and version = $13
            """, ct, userId, id, c.AreaId, c.Name, c.Note, c.Rule.Kind, (short)c.Rule.N, c.Rule.Unit, (short)c.Rule.Days, c.StartsOn, c.Paused,
            c.Minutes is { } m ? (short?)m : null, version);
        return n == 1 ? Change.Done : await ExistsAsync(userId, id, ct) ? Change.Stale : Change.NotFound;
    }

    public async Task<bool> SetPausedAsync(Guid userId, Guid id, bool paused, CancellationToken ct = default) =>
        await db.ExecAsync("update chore set paused = $3, version = version + 1, updated_at = now() where user_id = $1 and id = $2", ct, userId, id, paused) == 1;

    /// <summary>Deletes a chore with its history, only when it still has <paramref name="version"/> (the page showed that history).</summary>
    public async Task<Change> DeleteAsync(Guid userId, Guid id, int version, CancellationToken ct = default) =>
        await db.ExecAsync("delete from chore where user_id = $1 and id = $2 and version = $3", ct, userId, id, version) == 1 ? Change.Done
        : await ExistsAsync(userId, id, ct) ? Change.Stale : Change.NotFound;

    private Task<bool> ExistsAsync(Guid userId, Guid id, CancellationToken ct) =>
        db.ScalarAsync<bool>("select exists (select 1 from chore where user_id = $1 and id = $2)", ct, userId, id);

    /// <summary>The newest day done and the newest day settled before <paramref name="day"/>: what the chore stood at on that day (an entry afterwards settles from it).</summary>
    public async Task<(DateOnly? Done, DateOnly? Due)> StandBeforeAsync(Guid userId, Guid choreId, DateOnly day, CancellationToken ct = default)
    {
        var rows = await db.QueryAsync(
            "select max(k.done_on), max(k.due_on) from completion k join chore c on c.id = k.chore_id where c.user_id = $1 and k.chore_id = $2 and k.done_on < $3",
            r => (r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(1)), ct, userId, choreId, day);
        return rows[0];
    }

    /// <summary>How long a removed completion can be put back.</summary>
    public static readonly TimeSpan TrashWindow = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Writes one completion with the id the page made (UUID v7). The same id again on the same chore changes nothing, so a request sent twice (a retry,
    /// a double tap) makes one completion. An id already used on another of the person's chores is Stale (completion.taken); an id used anywhere else
    /// is NotFound, so the answer tells nothing about other people's rows. One transaction locks the chore.
    /// </summary>
    public Task<Change> CompleteAsync(Guid userId, Guid choreId, Completion k, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            await using (var lk = conn.Cmd(tx, "select 1 from chore where user_id = $1 and id = $2 for update", userId, choreId))
                if (await lk.ExecuteScalarAsync(ct) is null) return Change.NotFound;
            await using (var same = conn.Cmd(tx,
                """
                select c.id, c.user_id = $2 from (select chore_id from completion where id = $1 union all select chore_id from completion_trash where id = $1) x
                join chore c on c.id = x.chore_id limit 1
                """, k.Id, userId))
            await using (var r = await same.ExecuteReaderAsync(ct))
                if (await r.ReadAsync(ct)) return !r.GetBoolean(1) ? Change.NotFound : r.GetGuid(0) == choreId ? Change.Done : Change.Stale;
            await conn.ExecAsync(tx,
                "insert into completion (id, chore_id, user_id, done_on, done_at, entered_at, due_on, source, note) values ($1, $2, $3, $4, $5, $6, $7, $8, $9) on conflict (id) do nothing",
                ct, k.Id, choreId, userId, k.DoneOn, k.DoneAt, k.EnteredAt, k.DueOn, k.Source, k.Note);
            await conn.ExecAsync(tx, "update chore set version = version + 1 where id = $1", ct, choreId);
            return Change.Done;
        }, ct);

    /// <summary>
    /// Removes one completion of a chore of the person (asked for in the page; scope rule 2: never silently) into the trash, where it waits
    /// <see cref="TrashWindow"/> for its undo. Returns its chore, null when not found.
    /// </summary>
    public Task<Guid?> DeleteCompletionAsync(Guid userId, Guid completionId, DateTimeOffset now, CancellationToken ct = default) =>
        db.InTransactionAsync<Guid?>(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, "delete from completion_trash where removed_at < $1", ct, now - TrashWindow);
            Guid? chore = null;
            await using (var cmd = conn.Cmd(tx,
                """
                with gone as (delete from completion k using chore c where c.id = k.chore_id and c.user_id = $1 and k.id = $2 returning k.*)
                insert into completion_trash (id, chore_id, user_id, done_on, done_at, entered_at, due_on, source, note, removed_at)
                select id, chore_id, user_id, done_on, done_at, entered_at, due_on, source, note, $3 from gone returning chore_id
                """, userId, completionId, now))
                if (await cmd.ExecuteScalarAsync(ct) is Guid g) chore = g;
            if (chore is { } id) await conn.ExecAsync(tx, "update chore set version = version + 1 where id = $1", ct, id);
            return chore;
        }, ct);

    /// <summary>Puts a removed completion back exactly as it was, within <see cref="TrashWindow"/>, only on a chore of the person. Returns its chore, null when not found.</summary>
    public Task<Guid?> RestoreCompletionAsync(Guid userId, Guid completionId, DateTimeOffset now, CancellationToken ct = default) =>
        db.InTransactionAsync<Guid?>(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, "delete from completion_trash where removed_at < $1", ct, now - TrashWindow);
            Guid? chore = null;
            await using (var cmd = conn.Cmd(tx,
                """
                with back as (delete from completion_trash t using chore c where c.id = t.chore_id and c.user_id = $1 and t.id = $2 returning t.*)
                insert into completion (id, chore_id, user_id, done_on, done_at, entered_at, due_on, source, note)
                select id, chore_id, user_id, done_on, done_at, entered_at, due_on, source, note from back returning chore_id
                """, userId, completionId))
                if (await cmd.ExecuteScalarAsync(ct) is Guid g) chore = g;
            if (chore is { } id) await conn.ExecAsync(tx, "update chore set version = version + 1 where id = $1", ct, id);
            return chore;
        }, ct);
}
