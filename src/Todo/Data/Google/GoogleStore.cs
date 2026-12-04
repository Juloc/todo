using Base.Accounts;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Todo.Google;

public sealed record FlowRow(Guid UserId, string Verifier, string SessionHash, string RedirectUri, string? Code);
public sealed record GoogleClientRow(string ClientId, string ClientSecret);

public sealed record ConnectionRow(Guid UserId, string? AccountLabel, string? RefreshToken, string? AccessToken, DateTimeOffset? AccessExpiresAt, string Scopes, string Status, string? StatusReason,
    DateTimeOffset? ConnectedAt, DateTimeOffset? LastOkAt, DateTimeOffset NextSyncAt, DateTimeOffset? LastSyncAt, int FailStreak, string? LastError);

public sealed record ListRow(Guid Id, Guid UserId, string GoogleId, string Title, Guid? AreaId, bool Chosen, DateTimeOffset? Cursor, DateTimeOffset? SyncedAt, string State,
    string? ResumeToken, DateTimeOffset? ResumeMin, DateTimeOffset? ResumeNewest, int SkipRuns);

public sealed record RevokeRow(long Id, string Token, int Attempts);

public sealed record SyncLine(DateTimeOffset At, string Kind, string Detail);

/// <summary>
/// Everything the Google part keeps in the database outside the sync's own transactions.
/// <para>
/// STOPGAP (C-14): the encrypted token store, the flow rows and the revoke queue of an outside OAuth account belong to the base, which does not have them yet (the hub's flow, <c>HubFlowStore</c>, is
/// the same shape). Marked for the base chief; when base offers "connect an outside account", this class and <c>GoogleDoors</c> go. Tokens and the client secret go through the base's
/// <see cref="SecretBox"/> (AES-256-GCM, bound to an owner id, so a copied value of one person does not open as another's) and are only ever handed to server code, never to a response.
/// </para>
/// </summary>
public sealed class GoogleStore(NpgsqlDataSource db, SecretBox box, TimeProvider clock)
{
    /// <summary>The owner id the installation's client secret is encrypted for.</summary>
    private static readonly Guid ClientOwner = new("00000000-0000-7000-8000-00000000c11e");

    private const string ConnColumns = "user_id, account_label, refresh_token_enc, access_token_enc, access_expires_at, scopes, status, status_reason, connected_at, last_ok_at, next_sync_at, last_sync_at, fail_streak, last_error";

    public string Seal(string plain, Guid owner) => Convert.ToBase64String(box.Encrypt(plain, owner));

    /// <summary>A value that cannot be read (another key) gives "": the connection then fails as a lost token instead of the server.</summary>
    public string Open(string stored, Guid owner)
    {
        try { return box.Decrypt(Convert.FromBase64String(stored), owner) ?? ""; }
        catch (FormatException) { return ""; }
    }

    // ---------- the installation's client ----------

    public Task<GoogleClientRow?> GetClientAsync(CancellationToken ct = default) =>
        db.FirstAsync("select client_id, client_secret_enc from google_client where id = 1", r => new GoogleClientRow(r.GetString(0), Open(r.GetString(1), ClientOwner)), ct);

    /// <summary>
    /// Stores the client. When the client id is a DIFFERENT one, every grant made under the old client is orphaned (it cannot be refreshed or revoked with the new one's secret by the person), so in the same statement every stored refresh
    /// token is queued to be revoked and the Google rows of all people go (connections, lists, links, queued pushes, flows); items and tasks stay. The caller then works the revoke queue.
    /// </summary>
    /// <param name="redirectUris">The return addresses the uploaded client file lists (public values); empty when the client was entered by hand.</param>
    public Task SetClientAsync(string clientId, string clientSecret, CancellationToken ct = default, string[]? redirectUris = null) =>
        db.ExecAsync($$"""
            with chg as (select 1 from google_client where id = 1 and client_id <> $1),
                 {{ForgetAll("exists (select 1 from chg)")}}
            insert into google_client (id, client_id, client_secret_enc, redirect_uris) values (1, $1, $2, $3)
            on conflict (id) do update set client_id = $1, client_secret_enc = $2, redirect_uris = $3, updated_at = now()
            """, ct, clientId, Seal(clientSecret, ClientOwner), redirectUris ?? []);

    /// <summary>Removes the client: every grant is queued to be revoked and the Google rows of all people go, in one statement (see <see cref="SetClientAsync"/>). The caller then works the revoke queue.</summary>
    public Task RemoveClientAsync(CancellationToken ct = default) =>
        db.ExecAsync($$"""
            with {{ForgetAll("true")}}
            delete from google_client where id = 1
            """, ct);

    // the shared part of the two statements above: data-modifying CTEs a..e and the queue q, all under one condition
    private static string ForgetAll(string when) => $"""
        q as (insert into google_revoke_queue (user_id, token_enc) select user_id, refresh_token_enc from google_connection where refresh_token_enc is not null and {when}),
                 a as (delete from google_outbox where {when}),
                 b as (delete from google_link where {when}),
                 c as (delete from google_list where {when}),
                 d as (delete from google_oauth_flow where {when}),
                 e as (delete from google_connection where {when})
        """;

    // ---------- the connection of a person ----------

    private ConnectionRow ReadConn(NpgsqlDataReader r)
    {
        var id = r.GetGuid(0);
        return new(id, r.TextOrNull(1), r.TextOrNull(2) is { } rt ? Open(rt, id) : null, r.TextOrNull(3) is { } at ? Open(at, id) : null, r.IsDBNull(4) ? null : r.Time(4), r.GetString(5), r.GetString(6), r.TextOrNull(7),
            r.IsDBNull(8) ? null : r.Time(8), r.IsDBNull(9) ? null : r.Time(9), r.Time(10), r.IsDBNull(11) ? null : r.Time(11), r.GetInt32(12), r.TextOrNull(13));
    }

    public Task<ConnectionRow?> GetConnectionAsync(Guid userId, CancellationToken ct = default) =>
        db.FirstAsync($"select {ConnColumns} from google_connection where user_id = $1", ReadConn, ct, userId);

    /// <summary>The people whose turn it is: connected, active, and their time has come. One at a time, the oldest first.</summary>
    public Task<List<Guid>> DuePeopleAsync(int max, CancellationToken ct = default) =>
        db.QueryAsync("select c.user_id from google_connection c join users u on u.id = c.user_id where c.status = 'connected' and u.state = 'active' and c.next_sync_at <= $1 order by c.next_sync_at limit $2",
            r => r.GetGuid(0), ct, clock.GetUtcNow(), max);

    public Task SaveTokensAsync(Guid userId, string? refreshToken, string accessToken, DateTimeOffset expiresAt, string scopes, string? accountLabel, CancellationToken ct = default) =>
        db.ExecAsync("""
            insert into google_connection (user_id, refresh_token_enc, access_token_enc, access_expires_at, scopes, account_label, status, status_reason, connected_at, last_ok_at, next_sync_at)
            values ($1, $2, $3, $4, $5, $6, 'connected', null, $7, $7, $7)
            on conflict (user_id) do update set
              refresh_token_enc = coalesce($2, google_connection.refresh_token_enc), access_token_enc = $3, access_expires_at = $4,
              scopes = case when $5 = '' then google_connection.scopes else $5 end,
              account_label = coalesce($6, google_connection.account_label),
              status = 'connected', status_reason = null, fail_streak = 0, last_error = null, connected_at = coalesce(google_connection.connected_at, $7), last_ok_at = $7, next_sync_at = $7
            """, ct, userId, refreshToken is null ? null : Seal(refreshToken, userId), Seal(accessToken, userId), expiresAt, scopes, accountLabel, clock.GetUtcNow());

    public Task SaveAccessTokenAsync(Guid userId, string accessToken, DateTimeOffset expiresAt, CancellationToken ct = default) =>
        db.ExecAsync("update google_connection set access_token_enc = $2, access_expires_at = $3 where user_id = $1 and status = 'connected' and refresh_token_enc is not null", ct, userId, Seal(accessToken, userId), expiresAt);

    /// <summary>The saved access token counts as run out: the next call to <see cref="GoogleTokens"/> refreshes it.</summary>
    public Task ExpireAccessAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("update google_connection set access_expires_at = null where user_id = $1", ct, userId);

    public Task SetStatusAsync(Guid userId, string status, string? reason, CancellationToken ct = default) =>
        db.ExecAsync("update google_connection set status = $2, status_reason = $3 where user_id = $1", ct, userId, status, reason);

    /// <summary>A run ended well: the next one is in a minute when it wrote something, else in five.</summary>
    public Task RunOkAsync(Guid userId, bool wrote, CancellationToken ct = default) =>
        db.ExecAsync("update google_connection set last_sync_at = $2, last_ok_at = $2, fail_streak = 0, last_error = null, next_sync_at = $2 + $3 where user_id = $1", ct,
            userId, clock.GetUtcNow(), wrote ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5));

    /// <summary>A run failed with a class (never Google's text): the wait doubles from a minute up to an hour.</summary>
    public async Task RunFailedAsync(Guid userId, string failureClass, CancellationToken ct = default)
    {
        var streak = await db.ScalarAsync<int>("update google_connection set fail_streak = fail_streak + 1, last_error = $2 where user_id = $1 returning fail_streak", ct, userId, failureClass);
        await db.ExecAsync("update google_connection set next_sync_at = $2 where user_id = $1", ct, userId, clock.GetUtcNow() + Backoff.After(streak));
    }

    public Task SyncSoonAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("update google_connection set next_sync_at = least(next_sync_at, $2) where user_id = $1 and status = 'connected'", ct, userId, clock.GetUtcNow());

    // ---------- the sign-in flow at Google ----------

    public Task SaveFlowAsync(string stateHash, Guid userId, string verifier, string sessionHash, string redirectUri, CancellationToken ct = default) =>
        db.ExecAsync("""
            with purge as (delete from google_oauth_flow where created_at < now() - interval '10 minutes')
            insert into google_oauth_flow (state_hash, user_id, verifier_enc, session_hash, redirect_uri) values ($1, $2, $3, $4, $5)
            """, ct, stateHash, userId, Seal(verifier, userId), sessionHash, redirectUri);

    /// <summary>The code that came back from Google waits in the flow until the person's own session finishes it. Only an open flow without a code takes one.</summary>
    public async Task<bool> SetFlowCodeAsync(string stateHash, string code, CancellationToken ct = default)
    {
        var user = await db.ScalarAsync<Guid?>("select user_id from google_oauth_flow where state_hash = $1 and code_enc is null and created_at > now() - interval '10 minutes'", ct, stateHash);
        if (user is not { } id) return false;
        return await db.ExecAsync("update google_oauth_flow set code_enc = $2 where state_hash = $1 and code_enc is null", ct, stateHash, Seal(code, id)) == 1;
    }

    /// <summary>Spends a flow (deleted by the read): the state of the way back, whatever comes of it.</summary>
    public Task SpendFlowAsync(string stateHash, CancellationToken ct = default) =>
        db.ExecAsync("delete from google_oauth_flow where state_hash = $1", ct, stateHash);

    /// <summary>Takes the person's flow for THIS session that already holds a code (deleted by the read), only while younger than ten minutes.</summary>
    public Task<FlowRow?> TakeFinishableFlowAsync(Guid userId, string sessionHash, CancellationToken ct = default) =>
        db.FirstAsync("""
            delete from google_oauth_flow where state_hash = (
              select state_hash from google_oauth_flow where user_id = $1 and session_hash = $2 and code_enc is not null and created_at > now() - interval '10 minutes' order by created_at desc limit 1)
            returning user_id, verifier_enc, session_hash, redirect_uri, code_enc
            """, r => { var id = r.GetGuid(0); return new FlowRow(id, Open(r.GetString(1), id), r.GetString(2), r.GetString(3), r.TextOrNull(4) is { } c ? Open(c, id) : null); }, ct, userId, sessionHash);

    // ---------- one account, one person; tokens of deleted people ----------

    public Task<Guid?> ListHolderAsync(string googleListId, CancellationToken ct = default) =>
        db.ScalarAsync<Guid?>("select user_id from google_list where google_id = $1", ct, googleListId);

    public Task<Guid?> AccountHolderAsync(string label, CancellationToken ct = default) =>
        db.ScalarAsync<Guid?>("select user_id from google_connection where lower(account_label) = lower($1)", ct, label);

    /// <summary>
    /// Every token that must die at Google goes into the queue first (a disconnect, an account switch, a refused connect, a deleted person: the last by trigger) and leaves it only when Google has answered
    /// (<see cref="RevokeDoneAsync"/>). Encrypted for its owner like any token.
    /// </summary>
    public Task QueueRevokeAsync(Guid userId, string token, CancellationToken ct = default) =>
        db.ExecAsync("insert into google_revoke_queue (user_id, token_enc) values ($1, $2)", ct, userId, Seal(token, userId));

    /// <summary>The rows whose time has come (they stay in the queue until <see cref="RevokeDoneAsync"/>).</summary>
    public async Task<List<RevokeRow>> DueRevokesAsync(int max, CancellationToken ct = default)
    {
        var rows = await db.QueryAsync("select id, user_id, token_enc, attempts from google_revoke_queue where next_at <= $1 order by id limit $2", r => (Id: r.GetInt64(0), User: r.GetGuid(1), Token: r.GetString(2), Attempts: r.GetInt32(3)), ct, clock.GetUtcNow(), max);
        var open = new List<RevokeRow>();
        foreach (var r in rows)
        {
            var t = Open(r.Token, r.User);
            if (t.Length == 0) await RevokeDoneAsync(r.Id, ct);                // unreadable (another key): nothing to revoke with
            else open.Add(new(r.Id, t, r.Attempts));
        }
        return open;
    }

    public Task RevokeDoneAsync(long id, CancellationToken ct = default) => db.ExecAsync("delete from google_revoke_queue where id = $1", ct, id);

    /// <summary>Google did not answer: the next try is later, doubling from a minute up to an hour.</summary>
    public Task RevokeFailedAsync(long id, int attempts, CancellationToken ct = default) =>
        db.ExecAsync("update google_revoke_queue set attempts = $2, next_at = $3 where id = $1", ct, id, attempts + 1, clock.GetUtcNow() + Backoff.After(attempts + 1));

    /// <summary>The last resort of the queue: a row that Google never answered in a week is dropped (the token is that old; Google expires unused ones).</summary>
    public Task PurgeRevokeQueueAsync(CancellationToken ct = default) =>
        db.ExecAsync("delete from google_revoke_queue where created_at < now() - interval '7 days'", ct);

    /// <summary>Disconnect: the refresh token goes into the revoke queue and every Google row of the person goes (connection, lists, links, outbox, log), in ONE statement. The items and the tasks stay as they are.</summary>
    public Task ForgetPersonAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("""
            with q as (insert into google_revoke_queue (user_id, token_enc) select user_id, refresh_token_enc from google_connection where user_id = $1 and refresh_token_enc is not null),
                 a as (delete from google_outbox where user_id = $1),
                 b as (delete from google_link where user_id = $1),
                 c as (delete from google_list where user_id = $1),
                 d as (delete from google_oauth_flow where user_id = $1),
                 e as (delete from google_log where user_id = $1)
            delete from google_connection where user_id = $1
            """, ct, userId);

    /// <summary>A person connects another Google account: the old refresh token is queued to be revoked, and what belonged to the old account (lists, links, queued pushes) goes; items and tasks stay.</summary>
    public Task SwitchAccountAsync(Guid userId, CancellationToken ct = default) =>
        db.ExecAsync("""
            with q as (insert into google_revoke_queue (user_id, token_enc) select user_id, refresh_token_enc from google_connection where user_id = $1 and refresh_token_enc is not null),
                 a as (delete from google_outbox where user_id = $1),
                 b as (delete from google_link where user_id = $1),
                 c as (delete from google_list where user_id = $1)
            select 1
            """, ct, userId);

    // ---------- lists ----------

    private const string ListColumns = "id, user_id, google_id, title, area_id, chosen, cursor, synced_at, state, resume_token, resume_min, resume_newest, skip_runs";
    private static ListRow ReadList(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetBoolean(5), r.IsDBNull(6) ? null : r.Time(6), r.IsDBNull(7) ? null : r.Time(7), r.GetString(8),
        r.TextOrNull(9), r.IsDBNull(10) ? null : r.Time(10), r.IsDBNull(11) ? null : r.Time(11), r.GetInt32(12));

    public Task<List<ListRow>> ListsOfAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync($"select {ListColumns} from google_list where user_id = $1 order by lower(title), id", ReadList, ct, userId);

    public Task<List<ListRow>> ChosenListsAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync($"select {ListColumns} from google_list where user_id = $1 and chosen and area_id is not null and state <> 'gone' order by id", ReadList, ct, userId);

    /// <summary>
    /// Takes over the lists Google answered: new ones are added (not chosen), titles are kept current, and a list Google no longer has is marked gone. A list id another person holds is left out
    /// (the caller refuses a connect for it first). Returns how many lists the person has now.
    /// </summary>
    public async Task<int> UpsertListsAsync(Guid userId, IReadOnlyList<GoogleListInfo> lists, CancellationToken ct = default)
    {
        await db.InTransactionAsync(async (conn, tx) =>
        {
            foreach (var l in lists.Take(GoogleClient.MaxLists * 5))
                await conn.ExecAsync(tx, """
                    insert into google_list (id, user_id, google_id, title) values ($1, $2, $3, $4)
                    on conflict (google_id) do update set title = $4, state = case when google_list.state = 'gone' then 'ok' else google_list.state end
                    where google_list.user_id = $2
                    """, ct, Ids.New(), userId, l.Id, l.Title);
            await conn.ExecAsync(tx, "update google_list set state = 'gone' where user_id = $1 and not (google_id = any($2))", ct, userId, lists.Select(l => l.Id).ToArray());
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

    public Task<List<SyncLine>> LogOfAsync(Guid userId, int max, CancellationToken ct = default) =>
        db.QueryAsync("select at, kind, detail from google_log where user_id = $1 order by id desc limit $2", r => new SyncLine(r.Time(0), r.GetString(1), r.GetString(2)), ct, userId, max);
}
