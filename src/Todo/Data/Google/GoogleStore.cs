using Base.Core;
using Base.Data;
using Npgsql;

namespace Todo.Google;

public sealed record ListRow(Guid Id, Guid UserId, string GoogleId, string Title, Guid? AreaId, bool Chosen, DateTimeOffset? Cursor, DateTimeOffset? SyncedAt, string State,
    string? ResumeToken, DateTimeOffset? ResumeMin, DateTimeOffset? ResumeNewest, int SkipRuns);

public sealed record SyncLine(DateTimeOffset At, string Kind, string Detail);

/// <summary>
/// Everything the Google sync keeps in the database outside its own transactions: when a person's next run is due and how the last ones went, the task lists, the log. The connection itself (the account, the sealed tokens, the
/// state "connected" or "connect again"), the installation's client and the queue of tokens to revoke are the base's outside accounts (<c>OutsideStore</c>, <c>OutsideTokens</c>, base decision 367); this class touches none of their tokens.
/// </summary>
public sealed class GoogleStore(NpgsqlDataSource db, TimeProvider clock)
{
    /// <summary>
    /// The people whose turn it is: connected (the base's state), active, and their time has come. One at a time, the oldest first. A person whose connection says "connect again" is not run; a person with a sync row and no connection
    /// (it ended while the rows were being removed) is not either.
    /// </summary>
    public async Task<List<Guid>> DuePeopleAsync(int max, CancellationToken ct = default)
    {
        // a connected person without a sync row (a disconnect or a forget that stopped between the two removals) gets one again, or the sync would never run for them
        await db.ExecAsync("""
            insert into google_sync (user_id, next_sync_at) select a.user_id, $1 from outside_accounts a
            where a.provider = 'google' and a.state = 'connected' and not exists (select 1 from google_sync s where s.user_id = a.user_id) on conflict do nothing
            """, ct, clock.GetUtcNow());
        return await db.QueryAsync("""
            select s.user_id from google_sync s
            join outside_accounts a on a.user_id = s.user_id and a.provider = 'google' and a.state = 'connected'
            join users u on u.id = s.user_id
            where u.state = 'active' and u.hub_ended_at is null and s.next_sync_at <= $1 order by s.next_sync_at limit $2
            """, r => r.GetGuid(0), ct, clock.GetUtcNow(), max);
    }

    /// <summary>A person has connected (the base saved the account): the first run is due now, with a clean record.</summary>
    public Task StartSyncAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("""
            insert into google_sync (user_id, next_sync_at) values ($1, $2)
            on conflict (user_id) do update set next_sync_at = $2, fail_streak = 0, last_error = null
            """, ct, userId, clock.GetUtcNow());

    /// <summary>A run ended well: the next one is in the next round when pushes are still due (more than one run takes, or queued while it ran), else in a minute when it wrote something, else in five.</summary>
    public Task RunOkAsync(Guid userId, bool wrote, CancellationToken ct = default) =>
        db.ExecAsync("""
            update google_sync set last_sync_at = $2, last_ok_at = $2, fail_streak = 0, last_error = null,
                   next_sync_at = case when exists (select 1 from google_outbox o where o.user_id = $1 and not o.failed and o.next_at <= $2) then $2 else $2 + $3 end
            where user_id = $1
            """, ct, userId, clock.GetUtcNow(), wrote ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5));

    /// <summary>A run failed with a class (never Google's text): the wait doubles from a minute up to an hour.</summary>
    public async Task RunFailedAsync(Guid userId, string failureClass, CancellationToken ct = default)
    {
        var streak = await db.ScalarAsync<int>("update google_sync set fail_streak = fail_streak + 1, last_error = $2 where user_id = $1 returning fail_streak", ct, userId, failureClass);
        await db.ExecAsync("update google_sync set next_sync_at = $2 where user_id = $1", ct, userId, clock.GetUtcNow() + Backoff.After(streak));
    }

    public Task SyncSoonAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("update google_sync set next_sync_at = least(next_sync_at, $2) where user_id = $1", ct, userId, clock.GetUtcNow());

    /// <summary>
    /// What belonged to the person's Google account goes: the lists, the links, the queued pushes, the log and the sync row, in ONE statement. The items stay in Todo and the tasks stay in Google. The connection itself is the base's
    /// (<c>DisconnectOutside</c> or <c>OutsideStore.ForgetAsync</c>), so the caller forgets it too.
    /// </summary>
    public Task ForgetRowsAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync(ForgetRowsSql, ct, userId);

    /// <summary>The same inside a transaction of the caller, so Todo's rows and the base's connection of a person can go in ONE commit.</summary>
    public async Task ForgetRowsAsync(SqlTx tx, Guid userId, CancellationToken ct = default) => await tx.ExecAsync(ForgetRowsSql, ct, userId);

    private const string ForgetRowsSql = """
        with a as (delete from google_outbox where user_id = $1),
             b as (delete from google_link where user_id = $1),
             c as (delete from google_list where user_id = $1),
             d as (delete from google_log where user_id = $1),
             e as (insert into google_unlinked (item_id, user_id, list_google_id, google_id, parent_google_id, synced_hash, title_hash, note_hash, google_updated, closed_at)
                   select k.item_id, k.user_id, l.google_id, k.google_id, k.parent_google_id, k.synced_hash, k.title_hash, k.note_hash, k.google_updated, k.closed_at
                   from google_link k join google_list l on l.id = k.list_id where k.user_id = $1
                   on conflict (item_id) do update set list_google_id = excluded.list_google_id, google_id = excluded.google_id, parent_google_id = excluded.parent_google_id, synced_hash = excluded.synced_hash,
                       title_hash = excluded.title_hash, note_hash = excluded.note_hash, google_updated = excluded.google_updated, closed_at = excluded.closed_at)
        delete from google_sync where user_id = $1
        """;

    /// <summary>
    /// The person's own private area a list of Google belonged to before, or null, as an expression over <c>google_list l</c>: the area that holds the pairs kept at an unlink or a disconnect; without any pair an own area that is still empty and has the
    /// name a link gives. Never one that is linked to another list. Linking to it again makes nothing twice (<see cref="RestorePairsSql"/>).
    /// </summary>
    public const string OldAreaSql = """
        coalesce(
          (select i.area_id from google_unlinked u join item i on i.id = u.item_id join area a on a.id = i.area_id
           where u.user_id = l.user_id and u.list_google_id = l.google_id and a.owner_id = l.user_id and not exists (select 1 from google_list x where x.area_id = a.id and x.chosen)
           group by i.area_id order by count(*) desc, i.area_id desc limit 1),
          (select a.id from area a where a.owner_id = l.user_id and a.name in (left(l.title, 50), left(l.title, 50) || ' (Google)')
             and not exists (select 1 from item i where i.area_id = a.id) and not exists (select 1 from google_list x where x.area_id = a.id and x.chosen)
           order by a.id desc limit 1))
        """;

    /// <summary>Whether the person's connection is the placeholder a moved connection without an account label got (<see cref="GoogleMove.PlaceholderPrefix"/>).</summary>
    public async Task<bool> HasPlaceholderAccountAsync(Guid userId, CancellationToken ct = default) =>
        GoogleMove.IsPlaceholder(await db.ScalarAsync<string?>("select account_label from outside_accounts where user_id = $1 and provider = 'google'", ct, userId));

    /// <summary>A person connects ANOTHER Google account: what belonged to the old account (lists, links, queued pushes) goes; items and tasks stay. The log and the sync row stay (the person is still connected).</summary>
    public Task SwitchAccountRowsAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("""
            with a as (delete from google_outbox where user_id = $1),
                 b as (delete from google_link where user_id = $1),
                 c as (delete from google_unlinked where user_id = $1)
            delete from google_list where user_id = $1
            """, ct, userId);

    /// <summary>
    /// An unlink keeps who is paired with whom (no text): the links of the list ($1, its row id) move to <c>google_unlinked</c>, keyed by Google's list id. Linking the same list to the same area again takes
    /// them back (<see cref="RestorePairsSql"/>), so nothing is made twice. Run in the caller's transaction, before the links go.
    /// </summary>
    public const string KeepPairsSql = """
        insert into google_unlinked (item_id, user_id, list_google_id, google_id, parent_google_id, synced_hash, title_hash, note_hash, google_updated, closed_at)
        select k.item_id, k.user_id, l.google_id, k.google_id, k.parent_google_id, k.synced_hash, k.title_hash, k.note_hash, k.google_updated, k.closed_at
        from google_link k join google_list l on l.id = k.list_id where k.list_id = $1
        on conflict (item_id) do update set list_google_id = excluded.list_google_id, google_id = excluded.google_id, parent_google_id = excluded.parent_google_id, synced_hash = excluded.synced_hash,
            title_hash = excluded.title_hash, note_hash = excluded.note_hash, google_updated = excluded.google_updated, closed_at = excluded.closed_at
        """;

    /// <summary>
    /// Linking a list ($1, its row id) to an area ($4) of the person ($2) takes up the pairs kept for Google's list ($3) whose item is still the person's, in that area, not dropped and not in the bin; the rest
    /// of the kept pairs of that list are forgotten, except those of items in the bin (they may come back; the pull does not take their tasks as new items). A pair is decided by its fingerprint at the first pull, as always.
    /// </summary>
    public const string RestorePairsSql = """
        with back as (
          insert into google_link (item_id, user_id, list_id, google_id, parent_google_id, synced_hash, title_hash, note_hash, google_updated, closed_at)
          select u.item_id, u.user_id, $1, u.google_id, u.parent_google_id, u.synced_hash, u.title_hash, u.note_hash, u.google_updated, u.closed_at
          from google_unlinked u join item i on i.id = u.item_id
          where u.user_id = $2 and u.list_google_id = $3 and i.owner_id = $2 and i.area_id = $4 and i.state <> 'dropped' and i.deleted_at is null
          on conflict do nothing)
        delete from google_unlinked u where u.user_id = $2 and u.list_google_id = $3 and not exists (select 1 from item i where i.id = u.item_id and i.deleted_at is not null)
        """;

    // ---------- lists ----------

    private const string ListColumns = "id, user_id, google_id, title, area_id, chosen, cursor, synced_at, state, resume_token, resume_min, resume_newest, skip_runs";
    private static ListRow ReadList(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetBoolean(5), r.IsDBNull(6) ? null : r.Time(6), r.IsDBNull(7) ? null : r.Time(7), r.GetString(8),
        r.TextOrNull(9), r.IsDBNull(10) ? null : r.Time(10), r.IsDBNull(11) ? null : r.Time(11), r.GetInt32(12));

    public Task<List<ListRow>> ListsOfAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync($"select {ListColumns} from google_list where user_id = $1 order by lower(title), id", ReadList, ct, userId);

    public Task<List<ListRow>> ChosenListsAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync($"select {ListColumns} from google_list where user_id = $1 and chosen and area_id is not null and state <> 'gone' order by id", ReadList, ct, userId);

    /// <summary>
    /// Takes over the lists Google answered: new ones are added (not chosen), titles are kept current, and a list Google no longer has is marked gone, but only when the answer was read to its end (<paramref name="complete"/>): a cut answer says nothing about the lists it lacks. A list id another person holds is left out. Returns how many lists the person has now.
    /// </summary>
    public async Task<int> UpsertListsAsync(Guid userId, IReadOnlyList<GoogleListInfo> lists, bool complete, CancellationToken ct = default)
    {
        await db.InTransactionAsync(async (conn, tx) =>
        {
            foreach (var l in lists.Take(GoogleClient.MaxListPages * GoogleClient.PageSize))
                await conn.ExecAsync(tx, """
                    insert into google_list (id, user_id, google_id, title) values ($1, $2, $3, $4)
                    on conflict (google_id) do update set title = $4, state = case when google_list.state = 'gone' then 'ok' else google_list.state end
                    where google_list.user_id = $2
                    """, ct, Ids.New(), userId, l.Id, l.Title);
            if (complete) await conn.ExecAsync(tx, "update google_list set state = 'gone' where user_id = $1 and not (google_id = any($2))", ct, userId, lists.Select(l => l.Id).ToArray());
        }, ct);
        return (await ListsOfAsync(userId, ct)).Count;
    }

    // ---------- the log ----------

    /// <summary>The newest 200 lines of a person stay (the one place that says so; every writer of the log runs it).</summary>
    public const string TrimLogSql = "delete from google_log where user_id = $1 and id <= coalesce((select id from google_log where user_id = $1 order by id desc offset 200 limit 1), 0)";

    public async Task LogAsync(Guid userId, string kind, string detail, CancellationToken ct = default)
    {
        await db.ExecAsync("insert into google_log (user_id, kind, detail) values ($1, $2, $3)", ct, userId, kind, detail);
        await db.ExecAsync(TrimLogSql, ct, userId);
    }
}
