using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Google;

/// <summary>The same hash on both sides of the flow: the session that began a connect is the only one that may finish it (a hash of the session's id is in the flow row).</summary>
public static class GoogleFlow
{
    public static string SessionHash(Guid sessionId) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("todo-google-session:" + sessionId.ToString("D"))));

    public static string StateHash(string state) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state)));

    public static string NewState() => Pkce.Base64Url(RandomNumberGenerator.GetBytes(32));
}

/// <summary>At most one call per person and kind within a wait (the calls that make the server talk to Google on a button). In memory: a restart forgets it, which is harmless.</summary>
public sealed class GoogleThrottle(TimeProvider clock)
{
    private readonly ConcurrentDictionary<(Guid, string), DateTimeOffset> _last = new();

    /// <returns>0 when the call may go on, else the seconds to wait.</returns>
    public int Check(Guid userId, string kind, TimeSpan wait)
    {
        var now = clock.GetUtcNow();
        var key = (userId, kind);
        while (true)
        {
            if (!_last.TryGetValue(key, out var last)) { if (_last.TryAdd(key, now)) return 0; continue; }
            if (now - last < wait) return (int)Math.Ceiling((wait - (now - last)).TotalSeconds);
            if (_last.TryUpdate(key, now, last)) return 0;
        }
    }
}

public sealed record GoogleClientInput(string ClientId, string ClientSecret, string[]? RedirectUris = null)
{
    public Error? Check()
    {
        var v = new Validator();
        v.Text("client_id", ClientId, 200);
        v.Text("client_secret", ClientSecret, 200);
        if (ClientId.Any(char.IsWhiteSpace)) v.Fail("client_id", Validator.NotValid);
        if (ClientSecret.Any(char.IsWhiteSpace)) v.Fail("client_secret", Validator.NotValid);
        return v.Error;
    }
}

/// <summary>An administrator enters the installation's Google client (id and secret). The secret is encrypted (SecretBox) and never shown again. With the stand-in on, only a stand-in client is taken.</summary>
[NoTool("A secret is entered by a person, never by an AI.")]
public sealed class SaveGoogleClient(GoogleStore store, GoogleStandInGuard guard, GoogleRevoker revoker) : Service<GoogleClientInput, None>
{
    // Execute: the secret goes through the SecretBox before any statement; the store owns its connection (outside the request's budget, a settings form, not a page of the walkthrough)
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin) { Secret = true };

    protected override Error? Validate(GoogleClientInput input) => input.Check();

    protected override async ValueTask<Result<None>> Run(Call<GoogleClientInput> c)
    {
        if (guard.Refuses(c.In.ClientId)) return Error.Invalid("google.standin_client", "While the stand-in is on, only a stand-in client is taken.");
        await store.SetClientAsync(c.In.ClientId.Trim(), c.In.ClientSecret.Trim(), c.Ct, c.In.RedirectUris);
        await revoker.RunDueAsync(c.Ct);          // a changed client id queued every old grant
        return new None();
    }
}

/// <param name="Content">The text of the file Google lets an administrator download for a web client (at most 16 KB; <see cref="ClientFile"/> reads it).</param>
public sealed record ClientFileInput(string FileName, string Content);

/// <summary>
/// The main way to set up Google: the administrator uploads the client file from the Google console. It is read here, on the server, with strict limits (<see cref="ClientFile"/>: JSON only, 16 KB, only the three fields),
/// and stored as <see cref="SaveGoogleClient"/> stores it (the secret encrypted). Nothing of the file comes back in an answer.
/// </summary>
[NoTool("A secret is entered by a person, never by an AI.")]
public sealed class SaveGoogleClientFile(GoogleStore store, GoogleStandInGuard guard, GoogleRevoker revoker) : Service<ClientFileInput, None>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin) { Secret = true };

    protected override Error? Validate(ClientFileInput input)
    {
        if (ClientFile.RefuseName(input.FileName) is { } code) return Error.Invalid(code, "The file must be a .json file.");
        return System.Text.Encoding.UTF8.GetByteCount(input.Content) > ClientFile.MaxBytes ? new Error(ErrorKind.TooLarge, "google.file_too_big", "The file is too large.") : null;
    }

    protected override async ValueTask<Result<None>> Run(Call<ClientFileInput> c)
    {
        var (file, error) = ClientFile.Parse(System.Text.Encoding.UTF8.GetBytes(c.In.Content));
        if (file is null) return Error.Invalid(error!, "The file could not be used.");
        var check = new GoogleClientInput(file.ClientId, file.ClientSecret).Check();
        if (check is not null) return Error.Invalid("google.file_fields", "The file could not be used.");
        if (guard.Refuses(file.ClientId)) return Error.Invalid("google.standin_client", "While the stand-in is on, only a stand-in client is taken.");
        await store.SetClientAsync(file.ClientId, file.ClientSecret, c.Ct, file.RedirectUris);
        await revoker.RunDueAsync(c.Ct);          // a changed client id queued every old grant
        return new None();
    }
}

/// <summary>Takes the installation's client away. Every connected person is disconnected (their grants are queued to be revoked at Google and worked at once, retried if Google is unreachable); their items and their Google tasks stay as they are.</summary>
[NoTool("Removing the set-up is an administrator's own decision.")]
public sealed class RemoveGoogleClient(GoogleStore store, GoogleRevoker revoker) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await store.RemoveClientAsync(c.Ct);
        await revoker.RunDueAsync(c.Ct);
        return new None();
    }
}

/// <summary>What the set-up card shows of the client: the id shortened, the return addresses of the file. Never the secret (the service does not even read it).</summary>
public sealed record GoogleClientView(bool Present, string ClientIdShort, string[] RedirectUris);

[NoTool("The set-up card is for an administrator.")]
public sealed class ReadGoogleClient : Service<None, GoogleClientView>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<GoogleClientView>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync("select client_id, redirect_uris from google_client where id = 1", r => (Id: r.GetString(0), Uris: r.GetFieldValue<string[]>(1)), c.Ct);
        return rows.Count == 0 ? new GoogleClientView(false, "", []) : new GoogleClientView(true, ClientFile.Shorten(rows[0].Id), rows[0].Uris);
    }
}

/// <summary>Finishes a connect under the person's own session: the code that came back to the callback waits in THEIR flow for THIS session, and only here is it exchanged.</summary>
[NoTool("Connecting an account needs the person's own browser session.")]
public sealed class FinishGoogle(GoogleStore store, GoogleClient client, GoogleRevoker revoker, GoogleStandInGuard guard, TimeProvider clock) : Service<None, int>
{
    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, "items.write") { Secret = true };

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        if (c.Caller.Via != Via.Browser) return Error.Forbidden("google.browser_only", "Only the person's own session connects an account.");
        var user = c.UserId;
        var flow = await store.TakeFinishableFlowAsync(user, GoogleFlow.SessionHash(c.Caller.SessionId), c.Ct);
        if (flow is not { Code: { } code }) return Error.NotFound("google.no_flow", "There is no connect to finish (it ran out, or it was started in another session).");
        var cl = await store.GetClientAsync(c.Ct);
        if (cl is null || guard.Refuses(cl.ClientId)) return Error.Invalid("google.no_client", "Google is not set up for this installation.");

        TokenResponse t;
        try { t = await client.ExchangeCodeAsync(cl.ClientId, cl.ClientSecret, code, flow.RedirectUri, flow.Verifier, c.Ct); }
        catch (GoogleException) { return Error.Invalid("google.exchange_failed", "Google did not accept the sign-in."); }

        var existing = await store.GetConnectionAsync(user, c.Ct);
        string? label = null;
        List<GoogleListInfo> lists = [];
        try
        {
            label = await client.DefaultListIdAsync(t.AccessToken, c.Ct);
            lists = await client.ListListsAsync(t.AccessToken, c.Ct);
        }
        catch (GoogleException) { /* the checks below decide with what is known */ }

        var sameAccount = existing?.AccountLabel is { } old && label is not null && string.Equals(old, label, StringComparison.OrdinalIgnoreCase);
        var otherHolds = label is not null && await store.AccountHolderAsync(label, c.Ct) is { } holder && holder != user;
        foreach (var l in lists)
            if (await store.ListHolderAsync(l.Id, c.Ct) is { } owner && owner != user) otherHolds = true;

        // A grant that is refused here is queued to be revoked (and revoked at once when Google answers), but only when nothing else depends on it: Google revokes by grant, so the token of the same account
        // that is connected already, or of an account another person holds, would die with it. With an unknown account and an existing connection nothing is revoked.
        async Task RefuseAsync()
        {
            if (!sameAccount && !otherHolds && (existing is null || label is not null)) { await store.QueueRevokeAsync(user, t.RefreshToken ?? t.AccessToken, c.Ct); await revoker.RunDueAsync(c.Ct); }
        }

        if (!GoogleScopes.IsExactlyTasks(t.Scope)) { await RefuseAsync(); return Error.Invalid("google.scope", "Google granted another permission than the one asked for."); }
        // the account must be known: without it "one account, one person" cannot be checked, so nothing is kept
        if (label is null) { await RefuseAsync(); return Error.Invalid("google.account_unknown", "Google did not say which account this is."); }
        if (otherHolds) return Error.Conflict("google.account_in_use", "This Google account is connected by another person.");
        var switching = existing?.RefreshToken is { Length: > 0 } && existing.AccountLabel is not null && !sameAccount;
        if (t.RefreshToken is null && (switching || existing?.RefreshToken is not { Length: > 0 })) return Error.Invalid("google.no_refresh", "Google gave no long-lived access; connect again.");

        // another account for the same person: the old grant is queued to be revoked, and what belonged to the old account goes (items and tasks stay)
        if (switching) await store.SwitchAccountAsync(user, c.Ct);
        await store.SaveTokensAsync(user, t.RefreshToken, t.AccessToken, clock.GetUtcNow().AddSeconds(t.ExpiresIn), t.Scope, label, c.Ct);
        if (switching) await revoker.RunDueAsync(c.Ct);
        var count = await store.UpsertListsAsync(user, lists, c.Ct);
        await store.LogAsync(user, "connected", "Connected to Google Tasks.", c.Ct);
        return count;
    }
}

/// <summary>Disconnects: the refresh token is queued for revoking and every Google row of the person goes in one statement; the queue is worked at once and again by the worker until Google answers. The items in Todo and the tasks in Google stay as they are.</summary>
[NoTool("Disconnecting is the person's own decision.")]
public sealed class DisconnectGoogle(GoogleStore store, GoogleRevoker revoker) : Service<None, None>
{
    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, "items.write") { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await store.ForgetPersonAsync(c.UserId, c.Ct);
        await revoker.RunDueAsync(c.Ct);
        return new None();
    }
}

/// <summary>Asks Google for the person's task lists and keeps them (not chosen yet). At most once every 30 seconds per person.</summary>
[NoTool("Talks to Google on the person's button.")]
public sealed class RefreshGoogleLists(GoogleStore store, GoogleTokens tokens, GoogleClient client, GoogleThrottle throttle) : Service<None, int>
{
    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, "items.write");

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        if (throttle.Check(c.UserId, "lists", TimeSpan.FromSeconds(30)) is > 0 and var wait) return Error.TooMany(wait);
        var token = await tokens.AccessAsync(c.UserId, c.Ct);
        if (token is null) return Error.Conflict("google.not_connected", "Google is not connected.");
        try { return await store.UpsertListsAsync(c.UserId, await client.ListListsAsync(token, c.Ct), c.Ct); }
        catch (GoogleException) { return Error.Conflict("google.unreachable", "Google could not be reached."); }
    }
}

/// <param name="ListId">The id of the list in Todo (<c>google_list.id</c>), not Google's.</param>
/// <param name="AreaId">One of the person's own private areas, or null to make a new one named after the list.</param>
/// <param name="NewName">The name of the new area when none is given; empty: named after the list.</param>
public sealed record LinkInput(Guid ListId, Guid? AreaId, string? NewName = null);

/// <summary>Links a Google list to a private area of the person; every item of that area is then queued for Google, and the list is read in full. A new area is made when none is named.</summary>
[NoTool("Linking a list sends the person's items to Google: the person decides.")]
public sealed class LinkGoogleList : Service<LinkInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<Guid>> Run(Call<LinkInput> c)
    {
        var list = await c.Tx.QueryAsync("select title, chosen from google_list where id = $2 and user_id = $1 and state <> 'gone'", r => (Title: r.GetString(0), Chosen: r.GetBoolean(1)), c.Ct, c.UserId, c.In.ListId);
        if (list.Count == 0) return Error.NotFound();
        if (list[0].Chosen) return Error.Conflict("google.already_linked", "This list is linked already.");
        var chosen = await c.Tx.QueryAsync("select count(*) from google_list where user_id = $1 and chosen", r => r.GetInt64(0), c.Ct, c.UserId);
        if (chosen[0] >= GoogleClient.MaxLists) return Error.Conflict("google.too_many_lists", "Too many lists are linked.");

        Guid area;
        if (c.In.AreaId is { } given)
        {
            // only the person's own private area; a household area's items are not the person's to send
            var own = await c.Tx.QueryAsync("select 1 from area where id = $2 and owner_id = $1", r => r.GetInt32(0), c.Ct, c.UserId, given);
            if (own.Count == 0) return Error.Invalid("google.area", "Only one of your own private areas can be linked.");
            var taken = await c.Tx.QueryAsync("select 1 from google_list where area_id = $1 and chosen", r => r.GetInt32(0), c.Ct, given);
            if (taken.Count > 0) return Error.Conflict("google.area_linked", "This area is linked to another list already.");
            area = given;
        }
        else
        {
            area = Ids.New();
            var baseName = GoogleText.Clean(string.IsNullOrWhiteSpace(c.In.NewName) ? list[0].Title : c.In.NewName, 50);
            for (var n = 0; ; n++)
            {
                var name = n == 0 ? baseName : n == 1 ? baseName + " (Google)" : $"{baseName} (Google {n})";
                if (name.Length == 0) name = "Google";
                var made = await c.Tx.ExecAsync("insert into area (id, owner_id, name, icon) values ($1, $2, $3, 'list') on conflict do nothing", c.Ct, area, c.UserId, name);
                if (made == 1) break;
                if (n > 8) return Error.Conflict("google.area_name", "No free name for the new area.");
            }
        }
        await c.Tx.ExecAsync("update google_list set chosen = true, area_id = $2, cursor = null, resume_token = null, resume_min = null, resume_newest = null, skip_runs = 0, state = 'ok' where id = $1", c.Ct, c.In.ListId, area);
        // what is in the area already goes to Google; what is in the list comes in with the first pull
        await c.Tx.ExecAsync("""
            insert into google_outbox (user_id, item_id, op) select $1, id, 'upsert' from item where owner_id = $1 and area_id = $2 and state <> 'dropped'
            on conflict (item_id) where op = 'upsert' do update set next_at = now(), attempts = 0, failed = false, last_error = null
            """, c.Ct, c.UserId, area);
        await c.Tx.ExecAsync("update google_connection set next_sync_at = least(next_sync_at, now()) where user_id = $1", c.Ct, c.UserId);
        return area;
    }
}

/// <summary>Takes a list out of the sync. Nothing is deleted on either side: the items stay in Todo, the tasks stay in Google, the links end.</summary>
[NoTool("Unlinking is the person's own decision.")]
public sealed class UnlinkGoogleList : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var list = await c.Tx.QueryAsync("select area_id from google_list where id = $2 and user_id = $1 and chosen", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), c.Ct, c.UserId, c.In);
        if (list.Count == 0) return Error.NotFound();
        await c.Tx.ExecAsync("delete from google_outbox where user_id = $1 and (list_id = $2 or (op = 'upsert' and item_id in (select id from item where area_id = $3)))", c.Ct, c.UserId, c.In, list[0]);
        await c.Tx.ExecAsync("delete from google_link where list_id = $1", c.Ct, c.In);
        await c.Tx.ExecAsync("update google_list set chosen = false, area_id = null, cursor = null, resume_token = null, resume_min = null, resume_newest = null, skip_runs = 0 where id = $1", c.Ct, c.In);
        return new None();
    }
}

/// <summary>"Sync now": the person's next run is due at once. At most once every 30 seconds; the answer is the seconds to wait (0: it was set).</summary>
[NoTool("Starts a sync on the person's button.")]
public sealed class SyncGoogleNow(GoogleStore store, GoogleThrottle throttle) : Service<None, int>
{
    // Execute: a single update through the store, outside the request's budget (a button, not a page)
    public override ServiceInfo Info => new(Op.Execute, "items.write");

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        var wait = throttle.Check(c.UserId, "sync", TimeSpan.FromSeconds(30));
        if (wait > 0) return wait;
        await store.SyncSoonAsync(c.UserId, c.Ct);
        return 0;
    }
}

/// <summary>The Undo of a removal by the sync (Google deleted the task): the item opens again and is sent to Google as a new task. Only within 30 days, only the person's own item.</summary>
[NoTool("The removal's Undo is a button of the person.")]
public sealed class RestoreSyncRemoval : Service<Guid, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<Guid>> Run(Call<Guid> c)
    {
        // an update outside the sync: the trigger queues the insert at Google (the link ended with the removal)
        var back = await c.Tx.ExecAsync($"""
            update item i set state = case when i.rule_kind is null and exists (select 1 from completion k where k.item_id = i.id) then 'done' else 'open' end,
                   removed_by_sync_at = null, version = i.version + 1, updated_at = now()
            where {Visible.Item} and i.id = $2 and i.state = 'dropped' and i.removed_by_sync_at > now() - interval '30 days'
            """, c.Ct, c.UserId, c.In);
        return back == 1 ? c.In : Error.NotFound();
    }
}

public sealed record GoogleListView(Guid Id, string Title, bool Chosen, Guid? AreaId, string? AreaName, string State, DateTimeOffset? SyncedAt, int Tasks = 0);
public sealed record RemovedView(Guid ItemId, string Title, DateTimeOffset At);

/// <summary>What the Settings card "Google Tasks" shows. No token, no account label, no text of Google: only what the person needs.</summary>
public sealed record GoogleCard(bool Configured, string Status, string? StatusReason, bool FlowWaiting, DateTimeOffset? LastSyncAt, string? LastError, int Pending, int Failed,
    GoogleListView[] Lists, RemovedView[] Removed, SyncLine[] Log, DateTimeOffset? NextSyncAt = null);

/// <summary>The card's data in one batch. Status "none" when the person has not connected.</summary>
[NoTool("The card shows the person's own connection state to the person; an AI has no use for it.")]
public sealed class ReadGoogleCard : Service<None, GoogleCard>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<GoogleCard>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var configured = batch.Add("select 1 from google_client where id = 1", r => r.GetInt32(0));
        var conn = batch.Add("select status, status_reason, last_sync_at, last_error, next_sync_at from google_connection where user_id = $1", r => (Status: r.GetString(0), Reason: r.TextOrNull(1), Last: r.IsDBNull(2) ? (DateTimeOffset?)null : r.Time(2), Error: r.TextOrNull(3), Next: r.Time(4)), c.UserId);
        var flow = batch.Add("select 1 from google_oauth_flow where user_id = $1 and session_hash = $2 and code_enc is not null and created_at > now() - interval '10 minutes'", r => r.GetInt32(0), c.UserId, GoogleFlow.SessionHash(c.Caller.SessionId));
        var counts = batch.Add("select count(*) filter (where not failed), count(*) filter (where failed) from google_outbox where user_id = $1", r => (r.GetInt64(0), r.GetInt64(1)), c.UserId);
        var lists = batch.Add("""
            select l.id, l.title, l.chosen, l.area_id, a.name, l.state, l.synced_at, (select count(*)::int from google_link k where k.list_id = l.id) from google_list l left join area a on a.id = l.area_id
            where l.user_id = $1 order by lower(l.title), l.id
            """, r => new GoogleListView(r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.TextOrNull(4), r.GetString(5), r.IsDBNull(6) ? null : r.Time(6), r.GetInt32(7)), c.UserId);
        var removed = batch.Add("select id, title, removed_by_sync_at from item where owner_id = $1 and state = 'dropped' and removed_by_sync_at > now() - interval '30 days' order by removed_by_sync_at desc limit 20",
            r => new RemovedView(r.GetGuid(0), r.GetString(1), r.Time(2)), c.UserId);
        var log = batch.Add("select at, kind, detail from google_log where user_id = $1 order by id desc limit 20", r => new SyncLine(r.Time(0), r.GetString(1), r.GetString(2)), c.UserId);
        await batch.RunAsync(c.Ct);
        var (pending, failed) = counts.Items.Count > 0 ? counts.Items[0] : (0, 0);
        return conn.Items.Count == 0
            ? new GoogleCard(configured.Items.Count > 0, "none", null, flow.Items.Count > 0, null, null, 0, 0, [], [], [])
            : new GoogleCard(configured.Items.Count > 0, conn.Items[0].Status, conn.Items[0].Reason, flow.Items.Count > 0, conn.Items[0].Last, conn.Items[0].Error, (int)pending, (int)failed, [.. lists.Items], [.. removed.Items], [.. log.Items], conn.Items[0].Next);
    }
}
