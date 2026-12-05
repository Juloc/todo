using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Todo.Google;

/// <summary>What one run of <see cref="GoogleMove"/> did.</summary>
public sealed record GoogleMoved(bool Client, int Connected, int ConnectAgain, int Revokes, int OldTokensQueued = 0, int RevokesDropped = 0)
{
    public bool Any => Client || Connected + ConnectAgain + Revokes + OldTokensQueued + RevokesDropped > 0;
}

/// <summary>
/// The one-time move of Todo's own Google store (the stopgap of 0.6, docs/GOOGLE-SYNC.md) into the base's outside accounts (base decision 367). It runs at every start, right after the migrations, and does nothing once the old tables are empty or gone.
/// <para>
/// A migration in SQL cannot do it: the tokens and the client secret were sealed with the base's <see cref="SecretBox"/> bound to the person (the client secret: to a fixed id), and the base seals them bound to the provider, the purpose and the person
/// (<see cref="OutsideStore.Owner"/>), so each value is opened with the old binding and sealed again with the new one. The key is the same; no network is used and no token leaves the process.
/// </para>
/// <para>
/// A person is never lost silently: a connection whose tokens can be read and whose state was "connected" stays connected (the sync goes on as if nothing happened); one that was "connect again" already, or whose tokens can no longer be opened
/// (another key), or that has no account label, is stored as "connect again" (the person sees the button on the Google page) and keeps its account label when it has one, so connecting the same account again changes nothing of their lists and links.
/// A moved row is deleted from the old table in the same transaction, so a run twice never brings back a connection the person ended afterwards.
/// </para>
/// </summary>
public sealed class GoogleMove(NpgsqlDataSource db, SecretBox box, ILogger<GoogleMove> log)
{
    private const string Provider = "google";

    /// <summary>The start of the account label a connection without a label gets (the base requires one). It is a placeholder, not an account: connecting the real account is not "another account" (see <c>FinishGoogle</c>).</summary>
    public const string PlaceholderPrefix = "unknown-";

    public static bool IsPlaceholder(string? label) => label is not null && label.StartsWith(PlaceholderPrefix, StringComparison.Ordinal);

    /// <summary>The owner id the old store sealed the installation's client secret for.</summary>
    private static readonly Guid OldClientOwner = new("00000000-0000-7000-8000-00000000c11e");

    private string Seal(string plain, Guid owner) => Convert.ToBase64String(box.Encrypt(plain, owner));

    /// <summary>The value, or null when it cannot be opened (another key, damaged).</summary>
    private string? Open(string? stored, Guid owner)
    {
        if (string.IsNullOrEmpty(stored)) return null;
        try { return box.Decrypt(Convert.FromBase64String(stored), owner); }
        catch (FormatException) { return null; }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    private sealed record Old(Guid User, string? Label, string? Refresh, string? Access, DateTimeOffset? Expires, string Scopes, string Status, string? Reason, DateTimeOffset? ConnectedAt);

    public async Task<GoogleMoved> RunAsync(CancellationToken ct = default)
    {
        var present = await db.ScalarAsync<bool>("select to_regclass('google_connection') is not null and to_regclass('google_client') is not null and to_regclass('google_revoke_queue') is not null", ct);
        if (!present) return new(false, 0, 0, 0);

        var moved = await db.InTransactionAsync(async (conn, tx) =>
        {
            var q = new Q(conn, tx);
            var clientMoved = false;
            int connected = 0, again = 0, revokes = 0, kept = 0, dropped = 0;

            // the installation's client: the secret is sealed for the base's owner of a client secret
            var clients = await q.QueryAsync("select client_id, client_secret_enc from google_client where id = 1", r => (Id: r.GetString(0), Secret: r.GetString(1)), ct);
            if (clients.Count == 1)
            {
                if (Open(clients[0].Secret, OldClientOwner) is { Length: > 0 } secret)
                {
                    clientMoved = await q.ExecAsync("insert into outside_clients (provider, client_id, secret_sealed) values ($1, $2, $3) on conflict (provider) do nothing", ct,
                        Provider, clients[0].Id, Seal(secret, OutsideStore.Owner("client", Provider, null))) == 1;
                }
                await q.ExecAsync("delete from google_client where id = 1", ct);       // an unreadable secret is of no use: an administrator enters the client again, and every connection then says "connect again" by itself (the base finds no client)
            }

            // the connections of the people
            var rows = await q.QueryAsync("select user_id, account_label, refresh_token_enc, access_token_enc, access_expires_at, scopes, status, status_reason, connected_at from google_connection order by user_id",
                r => new Old(r.GetGuid(0), r.TextOrNull(1), r.TextOrNull(2), r.TextOrNull(3), r.IsDBNull(4) ? null : r.Time(4), r.GetString(5), r.GetString(6), r.TextOrNull(7), r.IsDBNull(8) ? null : r.Time(8)), ct);
            foreach (var o in rows)
            {
                var refresh = Open(o.Refresh, o.User);
                var access = Open(o.Access, o.User);
                var label = o.Label?.Trim() is { Length: > 0 and <= 300 } l ? l : null;
                var live = o.Status == "connected" && refresh is { Length: > 0 } && label is not null;
                var reason = live ? null : refresh is not { Length: > 0 } ? "token_unreadable" : label is null ? "account_unknown" : o.Reason ?? "moved";
                // an account label is required by the base; a connection that never had one gets one of its own that no real account can have, so it is shown as "connect again"
                var realLabel = label;
                label ??= PlaceholderPrefix + o.User.ToString("N");
                var made = await q.ExecAsync("""
                    insert into outside_accounts (user_id, provider, account_label, refresh_sealed, access_sealed, access_expires_at, scopes, state, state_reason, connected_at)
                    values ($1, $2, $3, $4, $5, $6, $7, $8, $9, coalesce($10, now()))
                    on conflict do nothing
                    """, ct, o.User, Provider, label,
                    refresh is { Length: > 0 } && realLabel is not null ? Seal(refresh, OutsideStore.Owner("refresh", Provider, o.User)) : null,       // a placeholder row keeps no token (see below)
                    live && access is { Length: > 0 } ? Seal(access, OutsideStore.Owner("access", Provider, o.User)) : null,
                    live && access is { Length: > 0 } ? o.Expires : null, o.Scopes, live ? "connected" : "needs_reconnect", reason, o.ConnectedAt);
                if (made == 1)
                {
                    if (live) connected++; else again++;
                    // a placeholder row holds no token: the real account is connected later, and a token kept here would be queued for revoking under the placeholder label, which the base cannot match to the new live grant (a provider revokes by grant, so it could end it). So the old token goes to the revoke queue now; the revoker runs within a minute of the start, long before a person can connect again.
                    if (realLabel is null && refresh is { Length: > 0 })
                    {
                        await q.ExecAsync("insert into outside_revoke_queue (user_id, provider, token_sealed, purpose) values ($1, $2, $3, 'revoke')", ct, o.User, Provider, Seal(refresh, OutsideStore.Owner("revoke", Provider, o.User)));
                        kept++;
                    }
                }
                else if (refresh is { Length: > 0 })
                {
                    // the base holds a row of this person already: the old row goes (below) and its refresh token must not be lost un-revoked, unless it IS the live token (a provider revokes by grant, so that would end the live grant).
                    // The old label travels with it: the base drops a revoke whose account is connected again.
                    var liveRefresh = Open((await q.QueryAsync("select refresh_sealed from outside_accounts where user_id = $1 and provider = $2", r => r.TextOrNull(0), ct, o.User, Provider)).FirstOrDefault(), OutsideStore.Owner("refresh", Provider, o.User));
                    if (liveRefresh != refresh)
                    {
                        await q.ExecAsync("insert into outside_revoke_queue (user_id, provider, token_sealed, purpose, account_label) values ($1, $2, $3, 'revoke', $4)", ct,
                            o.User, Provider, Seal(refresh, OutsideStore.Owner("revoke", Provider, o.User)), realLabel);
                        kept++;
                    }
                }
                await q.ExecAsync("insert into google_sync (user_id) values ($1) on conflict do nothing", ct, o.User);
                await q.ExecAsync("delete from google_connection where user_id = $1", ct, o.User);
            }

            // tokens still waiting to be revoked at Google: they keep waiting, in the base's queue
            var queued = await q.QueryAsync("select id, user_id, token_enc, attempts, next_at, created_at from google_revoke_queue order by id",
                r => (Id: r.GetInt64(0), User: r.GetGuid(1), Token: r.GetString(2), Attempts: r.GetInt32(3), Next: r.Time(4), Created: r.Time(5)), ct);
            foreach (var r in queued)
            {
                // the old queue has no account label, so the base could not tell such a revoke from the live grant of the same Google account (a provider revokes by grant): a person who is connected now keeps their grant, the queued token is let go
                if (await q.QueryAsync("select 1 from outside_accounts where user_id = $1 and provider = $2 and state = 'connected'", r2 => r2.GetInt32(0), ct, r.User, Provider) is { Count: > 0 }) dropped++;
                else if (Open(r.Token, r.User) is { Length: > 0 } token)
                {
                    await q.ExecAsync("insert into outside_revoke_queue (user_id, provider, token_sealed, purpose, attempts, next_at, created_at) values ($1, $2, $3, 'revoke', $4, $5, $6)", ct,
                        r.User, Provider, Seal(token, OutsideStore.Owner("revoke", Provider, r.User)), r.Attempts, r.Next, r.Created);
                    revokes++;
                }
                await q.ExecAsync("delete from google_revoke_queue where id = $1", ct, r.Id);
            }
            // a connect that was under way is not carried over: it lives ten minutes and the person starts it again
            if (await q.QueryAsync("select to_regclass('google_oauth_flow') is not null", r => r.GetBoolean(0), ct) is [true]) await q.ExecAsync("delete from google_oauth_flow", ct);
            return new GoogleMoved(clientMoved, connected, again, revokes, kept, dropped);
        }, ct);

        if (moved.Any) log.LogInformation("Google: moved to the base's outside accounts (client {Client}, {Connected} connected, {Again} to connect again, {Revokes} revokes waiting, {Kept} old tokens queued for revoking, {Dropped} revokes dropped for people who are connected).", moved.Client ? "yes" : "no", moved.Connected, moved.ConnectAgain, moved.Revokes, moved.OldTokensQueued, moved.RevokesDropped);
        return moved;
    }
}
