using System.Collections.Concurrent;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Npgsql;
using Todo.Logic;

namespace Todo.Google;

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
        v.Text("client_secret", ClientSecret, 500);
        if (ClientId.Any(char.IsWhiteSpace)) v.Fail("client_id", Validator.NotValid);
        if (ClientSecret.Any(char.IsWhiteSpace)) v.Fail("client_secret", Validator.NotValid);
        return v.Error;
    }
}

/// <summary>
/// What Todo does around the base's outside accounts that the base does not do for an app: it ends the Google connection of EVERY person (the client was removed or is another one now: a grant made under the old client cannot be refreshed any more),
/// with what Todo kept for them. Each person's token is queued for revoking first (<see cref="OutsideStore.ForgetAsync(Guid, string, CancellationToken)"/>) and the queue is worked at once; items and Google tasks stay as they are.
/// </summary>
public sealed class GoogleAccounts(NpgsqlDataSource db, GoogleStore store, OutsideStore outside, OutsideRevoker revoker)
{
    public async Task ForgetEveryoneAsync(CancellationToken ct)
    {
        var people = await db.QueryAsync("select user_id from outside_accounts where provider = $1 union select user_id from google_sync", r => r.GetGuid(0), ct, GoogleProvider.Name);
        foreach (var person in people)
        {
            // Todo's rows and the base's connection of a person go in ONE commit: a stop between the two would leave "connected" without a sync row
            await using var tx = await SqlTx.BeginAsync(db, ct);
            await store.ForgetRowsAsync(tx, person, ct);
            await outside.ForgetAsync(tx, person, GoogleProvider.Name, ct);
            await tx.CommitAsync(ct);
        }
        foreach (var person in people) await revoker.TryRunDueAsync(person, ct);
    }

    /// <summary>
    /// Stores the installation's client with the return addresses its file lists. When the client id is a DIFFERENT one, every connection ends first (see <see cref="ForgetEveryoneAsync"/>). The secret is sealed by the base's store and never read back.
    /// </summary>
    public async Task SaveClientAsync(string clientId, string clientSecret, string[] redirectUris, CancellationToken ct)
    {
        var old = await db.ScalarAsync<string>("select client_id from outside_clients where provider = $1", ct, GoogleProvider.Name);
        if (old is not null && old != clientId) await ForgetEveryoneAsync(ct);
        await outside.SetClientAsync(GoogleProvider.Name, clientId, clientSecret, ct);
        await db.ExecAsync("insert into google_client_file (id, redirect_uris) values (1, $1) on conflict (id) do update set redirect_uris = $1", ct, (object)redirectUris);
    }

    /// <summary>
    /// Removes the client: every connection ends first (with Todo's own Google rows, which the base does not know), then the base's <see cref="OutsideStore.RemoveClientAsync"/> removes the client with what is left of its flows and connections
    /// (their tokens queued for revoking), and Todo's file of return addresses goes.
    /// </summary>
    public async Task RemoveClientAsync(CancellationToken ct)
    {
        await ForgetEveryoneAsync(ct);
        await outside.RemoveClientAsync(GoogleProvider.Name, ct);
        await db.ExecAsync("delete from google_client_file where id = 1", ct);
    }
}

/// <summary>
/// An administrator enters the installation's Google client (id and secret) by hand. The secret is sealed by the base's store and never shown again; a person who confirms it is them within the last five minutes enters it (the base's rule for a secret
/// that lets the app act at a provider, the same purpose as <c>SaveOutsideClient</c>). Todo's own service instead of the base's because a client with ANOTHER id ends every connection (their grants cannot be refreshed any more) and because the
/// return addresses of an uploaded file are kept for the page. While the base's stand-in is on, only a stand-in client is taken.
/// </summary>
[NoTool("A secret is entered by a person, never by an AI.")]
public sealed class SaveGoogleClient(GoogleAccounts accounts, OutsideStandInGuard standIn) : Service<GoogleClientInput, None>
{
    // Execute: the secret goes through the base's store before any statement and the store owns its connection (a settings form, not a page of the walkthrough)
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin) { StepUp = "outside.client", Secret = true };

    protected override Error? Validate(GoogleClientInput input) => input.Check();

    protected override async ValueTask<Result<None>> Run(Call<GoogleClientInput> c)
    {
        if (standIn.Refuses(c.In.ClientId.Trim())) return Error.Invalid("outside.standin_client", "While the stand-in is on, only a stand-in client is taken.");
        await accounts.SaveClientAsync(c.In.ClientId.Trim(), c.In.ClientSecret.Trim(), c.In.RedirectUris ?? [], c.Ct);
        return new None();
    }
}

/// <param name="Content">The text of the file Google lets an administrator download for a web client (at most 16 KB; <see cref="ClientFile"/> reads it).</param>
public sealed record ClientFileInput(string FileName, string Content);

/// <summary>
/// The main way to set up Google: the administrator uploads the client file from the Google console. It is read here, on the server, with strict limits (<see cref="ClientFile"/>: JSON only, 16 KB, only the three fields),
/// and stored as <see cref="SaveGoogleClient"/> stores it (the secret sealed). Nothing of the file comes back in an answer.
/// </summary>
[NoTool("A secret is entered by a person, never by an AI.")]
public sealed class SaveGoogleClientFile(GoogleAccounts accounts, OutsideStandInGuard standIn) : Service<ClientFileInput, None>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin) { StepUp = "outside.client", Secret = true };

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
        if (standIn.Refuses(file.ClientId)) return Error.Invalid("outside.standin_client", "While the stand-in is on, only a stand-in client is taken.");
        await accounts.SaveClientAsync(file.ClientId, file.ClientSecret, file.RedirectUris, c.Ct);
        return new None();
    }
}

/// <summary>Takes the installation's client away. Every connected person is disconnected (their grants are queued to be revoked at Google and worked at once, retried if Google is unreachable); their items and their Google tasks stay as they are.</summary>
[NoTool("Removing the set-up is an administrator's own decision.")]
public sealed class RemoveGoogleClient(GoogleAccounts accounts) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await accounts.RemoveClientAsync(c.Ct);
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
        var rows = await c.Sql.QueryAsync("select o.client_id, coalesce(f.redirect_uris, '{}') from outside_clients o left join google_client_file f on f.id = 1 where o.provider = $1",
            r => (Id: r.GetString(0), Uris: r.GetFieldValue<string[]>(1)), c.Ct, GoogleProvider.Name);
        return rows.Count == 0 ? new GoogleClientView(false, "", []) : new GoogleClientView(true, ClientFile.Shorten(rows[0].Id), rows[0].Uris);
    }
}

/// <summary>
/// Finishes a connect under the person's own session: the base takes the code that came back to its callback (it waits in THEIR flow for THIS session), exchanges it, asks the hook which account it is and keeps the sealed tokens
/// (<see cref="OutsideConnect.FinishAsync"/>); then Todo starts the person's sync, forgets what belonged to a previous account when the person connected another one, reads the person's task lists and writes the log line. The answer is the number of lists.
/// </summary>
[NoTool("Connecting an account needs the person's own browser session.")]
public sealed class FinishGoogle(OutsideConnect connect, OutsideRegistry registry, OutsideTokens tokens, GoogleClient client, GoogleStore store) : Service<None, int>
{
    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, "items.write") { Secret = true };

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        var user = c.UserId;
        // a connection moved from the old store without an account label holds a placeholder label, not an account: the real account that replaces it is the same person's own, so nothing of theirs goes (GoogleMove)
        var placeholder = await store.HasPlaceholderAccountAsync(user, c.Ct);
        var done = await connect.FinishAsync(c.Caller, registry.Find(GoogleProvider.Name)!, c.Client, c.Ct);
        if (!done.Ok) return done.Error!;
        // another account for the same person: what belonged to the old account goes (items and tasks stay); the base has queued the old grant for revoking
        if (done.Value.Switched && !placeholder) await store.SwitchAccountRowsAsync(user, c.Ct);
        await store.StartSyncAsync(user, c.Ct);
        var count = 0;
        try
        {
            if (await tokens.AccessTokenAsync(user, GoogleProvider.Name, c.Ct) is { } token)
            {
                var answer = await client.ListListsAsync(token, c.Ct);
                count = await store.UpsertListsAsync(user, answer.Lists, answer.Complete, c.Ct);
            }
        }
        catch (Exception e) when (e is GoogleException or OutsideException) { /* the lists come with the first run */ }
        await store.LogAsync(user, "connected", "Connected to Google Tasks.", c.Ct);
        return count;
    }
}

/// <summary>Disconnects: what Todo kept for the person goes (lists, links, queued pushes, log), then the base takes the connection back (the refresh token is queued for revoking and worked at once, retried until Google answers). The items in Todo and the tasks in Google stay as they are.</summary>
[NoTool("Disconnecting is the person's own decision.")]
public sealed class DisconnectGoogle(OutsideConnect connect, OutsideRegistry registry, GoogleStore store) : Service<None, None>
{
    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, "items.write") { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        // two commits (the base's disconnect audits and works the revoke): a stop between them leaves "connected" without a sync row, which DuePeopleAsync makes again
        await store.ForgetRowsAsync(c.UserId, c.Ct);
        await connect.DisconnectAsync(c.Caller, registry.Find(GoogleProvider.Name)!, c.Client, c.Ct);
        return new None();
    }
}

/// <summary>Asks Google for the person's task lists and keeps them (not chosen yet). At most once every 30 seconds per person.</summary>
[NoTool("Talks to Google on the person's button.")]
public sealed class RefreshGoogleLists(GoogleStore store, OutsideTokens tokens, GoogleClient client, GoogleThrottle throttle) : Service<None, int>
{
    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, "items.write");

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        if (throttle.Check(c.UserId, "lists", TimeSpan.FromSeconds(30)) is > 0 and var wait) return Error.TooMany(wait);
        try
        {
            var token = await tokens.AccessTokenAsync(c.UserId, GoogleProvider.Name, c.Ct);
            if (token is null) return Error.Conflict("google.not_connected", "Google is not connected.");
            try
            {
                var answer = await client.ListListsAsync(token, c.Ct);
                return await store.UpsertListsAsync(c.UserId, answer.Lists, answer.Complete, c.Ct);
            }
            catch (GoogleException e) when (e.Failure == GoogleFailure.Auth)
            {
                await tokens.RejectedAsync(c.UserId, GoogleProvider.Name, token, c.Ct);          // the base decides: ask again, or the person must connect again
                return Error.Conflict("google.unreachable", "Google could not be reached.");
            }
        }
        catch (Exception e) when (e is GoogleException or OutsideException) { return Error.Conflict("google.unreachable", "Google could not be reached."); }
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
        var list = await c.Tx.QueryAsync("select title, chosen, google_id from google_list where id = $2 and user_id = $1 and state <> 'gone'", r => (Title: r.GetString(0), Chosen: r.GetBoolean(1), GoogleId: r.GetString(2)), c.Ct, c.UserId, c.In.ListId);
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
        // the same list linked to the same area again: the pairs an unlink kept come back, so the first pull decides each pair by its fingerprint and nothing is made twice
        await c.Tx.ExecAsync(GoogleStore.RestorePairsSql, c.Ct, c.In.ListId, c.UserId, list[0].GoogleId, area);
        // what is in the area already goes to Google (an item that is paired already is left to the pull); what is in the list comes in with the first pull
        await c.Tx.ExecAsync("""
            insert into google_outbox (user_id, item_id, op) select $1, id, 'upsert' from item where owner_id = $1 and area_id = $2 and state <> 'dropped' and deleted_at is null
              and not exists (select 1 from google_link k where k.item_id = item.id)
            on conflict (item_id) where op = 'upsert' do update set next_at = now(), attempts = 0, failed = false, last_error = null
            """, c.Ct, c.UserId, area);
        await c.Tx.ExecAsync("update google_sync set next_sync_at = least(next_sync_at, now()) where user_id = $1", c.Ct, c.UserId);
        return area;
    }
}

/// <summary>The one way a Google list leaves the sync: the person's unlink, and the deleting of the linked area, both come here.</summary>
internal static class GoogleUnlinking
{
    /// <summary>Ends the link of list <paramref name="listId"/> (its area is <paramref name="areaId"/>): nothing is deleted at either side, no delete is queued for the items, the list is no longer chosen.</summary>
    public static async ValueTask EndAsync(SqlTx tx, Guid user, Guid listId, Guid? areaId, CancellationToken ct)
    {
        // what waits to be looked at stops; a delete that waits (the person deleted the item) stays and runs, so the task does not come back as a new item when the list is linked again
        await tx.ExecAsync("delete from google_outbox where user_id = $1 and op = 'upsert' and item_id in (select id from item where area_id = $2)", ct, user, areaId);
        await tx.ExecAsync(GoogleStore.KeepPairsSql, ct, listId);
        await tx.ExecAsync("delete from google_skipped where list_id = $1", ct, listId);
        await tx.ExecAsync("delete from google_link where list_id = $1", ct, listId);
        await tx.ExecAsync("update google_list set chosen = false, area_id = null, cursor = null, resume_token = null, resume_min = null, resume_newest = null, skip_runs = 0 where id = $1", ct, listId);
    }

    /// <summary>The chosen list linked to the area, if any, is unlinked; for the deleting of an area, before the delete.</summary>
    public static async ValueTask EndForAreaAsync(SqlTx tx, Guid user, Guid areaId, CancellationToken ct)
    {
        foreach (var list in await tx.QueryAsync("select id from google_list where user_id = $1 and area_id = $2 and chosen", r => r.GetGuid(0), ct, user, areaId))
            await EndAsync(tx, user, list, areaId, ct);
    }
}

/// <summary>Takes a list out of the sync. Nothing is deleted on either side: the items stay in Todo, the tasks stay in Google, the links end (the pairs are kept for a new link of the same list to the same area).</summary>
[NoTool("Unlinking is the person's own decision.")]
public sealed class UnlinkGoogleList : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var list = await c.Tx.QueryAsync("select area_id from google_list where id = $2 and user_id = $1 and chosen", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), c.Ct, c.UserId, c.In);
        if (list.Count == 0) return Error.NotFound();
        await GoogleUnlinking.EndAsync(c.Tx, c.UserId, c.In, list[0], c.Ct);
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
        var configured = batch.Add("select 1 from outside_clients where provider = $1", r => r.GetInt32(0), GoogleProvider.Name);
        // the base's own read of a person's connection (never a token), and what the sync keeps for the person
        var account = batch.Add(OutsideStore.ViewSql, OutsideStore.ReadView, c.UserId, GoogleProvider.Name);
        var sync = batch.Add("select last_sync_at, last_error, next_sync_at from google_sync where user_id = $1", r => (Last: r.IsDBNull(0) ? (DateTimeOffset?)null : r.Time(0), Error: r.TextOrNull(1), Next: (DateTimeOffset?)r.Time(2)), c.UserId);
        var flow = batch.Add("select 1 from outside_flows where user_id = $1 and provider = $3 and session_hash = $2 and code_sealed is not null and expires_at > now()", r => r.GetInt32(0), c.UserId, OutsideRules.SessionHash(c.Caller.SessionId), GoogleProvider.Name);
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
        if (account.Items.Count == 0 || !account.Items[0].Connected)
            return new GoogleCard(configured.Items.Count > 0, "none", null, flow.Items.Count > 0, null, null, 0, 0, [], [], []);
        var (last, error, next) = sync.Items.Count > 0 ? sync.Items[0] : ((DateTimeOffset?)null, (string?)null, (DateTimeOffset?)null);
        return new GoogleCard(configured.Items.Count > 0, account.Items[0].State, account.Items[0].StateReason, flow.Items.Count > 0, last, error, (int)pending, (int)failed, [.. lists.Items], [.. removed.Items], [.. log.Items], next);
    }
}
