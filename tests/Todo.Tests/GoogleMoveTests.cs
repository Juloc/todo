using Base.Accounts;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Todo.Google;

namespace Todo.Tests;

/// <summary>
/// The move of Todo's own Google store (0.6) into the base's outside accounts (docs/GOOGLE-SYNC.md, section 9): a person who was connected stays connected, one who cannot be moved as connected is marked "connect again" and is never lost silently,
/// the client and the queued revokes come along, a move runs once, and a person who ended their connection afterwards does not come back.
/// </summary>
public class GoogleMoveTests
{
    private static readonly Guid OldClientOwner = new("00000000-0000-7000-8000-00000000c11e");
    private const string Scope = GoogleScopes.Tasks;

    /// <summary>A value as the old store sealed it: Base64 of the SecretBox, bound to the person (the client secret: to a fixed id).</summary>
    private static string Old(GoogleWorld w, string plain, Guid owner) => Convert.ToBase64String(w.Svc<SecretBox>().Encrypt(plain, owner));

    private static async Task OldClientAsync(GoogleWorld w, string id, string secret) =>
        await w.Kit.SqlAsync("insert into google_client (id, client_id, client_secret_enc) values (1, $1, $2)", id, Old(w, secret, OldClientOwner));

    private static async Task OldConnectionAsync(GoogleWorld w, Guid user, string? label, string? refresh, string? access, string status = "connected", string? reason = null, Guid? sealedFor = null)
    {
        var owner = sealedFor ?? user;
        await w.Kit.SqlAsync("""
            insert into google_connection (user_id, account_label, refresh_token_enc, access_token_enc, access_expires_at, scopes, status, status_reason, connected_at, next_sync_at, fail_streak, last_error)
            values ($1, $2, $3, $4, now() + interval '1 hour', $5, $6, $7, now() - interval '3 days', now() + interval '7 minutes', 2, 'RateLimited')
            """, user, label, refresh is null ? null : Old(w, refresh, owner), access is null ? null : Old(w, access, owner), Scope, status, reason);
    }

    [Fact]
    public async Task A_connected_person_stays_connected_with_the_same_tokens_and_the_client_and_the_queued_revoke_come_along()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        await OldClientAsync(w, "1234-real.apps.googleusercontent.com", "real-secret-value");
        await OldConnectionAsync(w, w.Anna.Id, "list-anna", "refresh-anna", "access-anna");
        await w.Kit.SqlAsync("insert into google_sync (user_id, fail_streak, last_error) values ($1, 2, 'RateLimited') on conflict (user_id) do update set fail_streak = 2, last_error = 'RateLimited'", w.Anna.Id);          // what the migration copied from the old connection
        await w.Kit.SqlAsync("insert into google_revoke_queue (user_id, token_enc, attempts) values ($1, $2, 3)", w.Ben.Id, Old(w, "old-token-of-ben", w.Ben.Id));

        var moved = await w.Svc<GoogleMove>().RunAsync();

        Assert.True(moved.Client);
        Assert.Equal(1, moved.Connected);
        Assert.Equal(0, moved.ConnectAgain);
        Assert.Equal(1, moved.Revokes);
        var store = w.Svc<OutsideStore>();
        var row = (await store.GetAsync(w.Anna.Id, GoogleProvider.Name))!;
        Assert.Equal("connected", row.State);
        Assert.Equal("list-anna", row.Label);
        Assert.Equal("refresh-anna", row.RefreshToken);
        Assert.Equal("access-anna", row.AccessToken);
        Assert.Equal(Scope, row.Scopes);
        var client = (await store.GetClientAsync(GoogleProvider.Name))!;
        Assert.Equal("1234-real.apps.googleusercontent.com", client.ClientId);
        Assert.Equal("real-secret-value", client.ClientSecret);
        Assert.DoesNotContain("real-secret-value", (string)(await w.Kit.SqlAsync("select secret_sealed from outside_clients"))!);
        Assert.DoesNotContain("refresh-anna", (string)(await w.Kit.SqlAsync("select refresh_sealed from outside_accounts"))!);
        // the sync's own columns kept their values (the migration copied them); the person is due as before
        var sync = (await w.Store.GetSyncAsync(w.Anna.Id))!;
        Assert.Equal(2, sync.FailStreak);
        Assert.Equal("RateLimited", sync.LastError);
        // the base hands the moved access token out while it is fresh, and the revoke waits in the base's queue with its attempts
        Assert.Equal("access-anna", await w.Svc<OutsideTokens>().AccessTokenAsync(w.Anna.Id, GoogleProvider.Name, default));
        var due = await store.DueRevokesAsync(10);
        Assert.Equal("old-token-of-ben", Assert.Single(due).Token);
        Assert.Equal(3, due[0].Attempts);
        // the card of the moved person: connected
        Assert.Equal("connected", (await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
        // the old rows are gone: a move runs once
        foreach (var table in new[] { "google_client", "google_connection", "google_revoke_queue" })
            Assert.Equal(0, await w.CountAsync($"select count(*) from {table}"));
        Assert.False((await w.Svc<GoogleMove>().RunAsync()).Any);
    }

    [Fact]
    public async Task A_person_who_cannot_be_moved_as_connected_is_marked_connect_again_never_lost_and_keeps_the_account()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        await OldClientAsync(w, "1234-real.apps.googleusercontent.com", "real-secret-value");
        // Ben was "connect again" already; Anna's token was sealed under another key (it does not open for her); a third person has no account label
        await OldConnectionAsync(w, w.Ben.Id, "list-ben", "refresh-ben", null, status: "needs_reconnect", reason: "invalid_grant");
        await OldConnectionAsync(w, w.Anna.Id, "list-anna", "refresh-anna", "access-anna", sealedFor: w.Ben.Id);
        var cy = await w.Kit.AddPersonAsync("cy", "member");
        await OldConnectionAsync(w, cy.Id, null, "refresh-cy", "access-cy");

        var moved = await w.Svc<GoogleMove>().RunAsync();

        Assert.Equal(0, moved.Connected);
        Assert.Equal(3, moved.ConnectAgain);
        var store = w.Svc<OutsideStore>();
        var ben = (await store.GetAsync(w.Ben.Id, GoogleProvider.Name))!;
        Assert.Equal("needs_reconnect", ben.State);
        Assert.Equal("invalid_grant", ben.StateReason);
        Assert.Equal("list-ben", ben.Label);
        var anna = (await store.GetAsync(w.Anna.Id, GoogleProvider.Name))!;
        Assert.Equal("needs_reconnect", anna.State);
        Assert.Equal("token_unreadable", anna.StateReason);
        Assert.Equal("list-anna", anna.Label);                                                         // the account is kept: connecting it again changes nothing of the person's lists
        Assert.Null(anna.RefreshToken);
        var noLabel = (await store.GetAsync(cy.Id, GoogleProvider.Name))!;
        Assert.Equal("needs_reconnect", noLabel.State);
        Assert.Equal("account_unknown", noLabel.StateReason);
        // the card and the sync both say "connect again": nobody is silently dropped, nobody is run
        foreach (var person in new[] { w.Ben, w.Anna })
            Assert.Equal("needs_reconnect", (await w.RunAsync(person.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
        Assert.Empty(await w.Store.DuePeopleAsync(10));
        Assert.Equal(3, await w.CountAsync("select count(*) from outside_accounts"));
    }

    [Fact]
    public async Task Connecting_again_after_the_move_keeps_the_lists_and_links_of_the_same_account_and_replaces_those_of_another()
    {
        await using var w = await GoogleWorld.StartAsync();
        // Ben: connected under the old store with the account "acc-ben" (its default list is acc-ben-list-1), a linked list and an item in it
        w.Stand.List("acc-ben", "Mine");
        await OldConnectionAsync(w, w.Ben.Id, "acc-ben-list-1", "refresh-ben", "access-ben", sealedFor: w.Anna.Id);                                   // the token does not open: "connect again"
        var area = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Mine', 'list')", area, w.Ben.Id);
        var list = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into google_list (id, user_id, google_id, title, area_id, chosen) values ($1, $2, 'acc-ben-list-1', 'Mine', $3, true)", list, w.Ben.Id, area);
        var item = await w.ItemAsync(w.Ben.Id, area, "Bread");
        await w.Kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) values ($1, $2, $3, 'task-1', 'h')", item, w.Ben.Id, list);
        await w.Svc<GoogleMove>().RunAsync();
        Assert.Equal("needs_reconnect", (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);

        // the same account again: connected, and the link of the item is still there (no duplicate item would come from the next read)
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben")).Ok);
        Assert.Equal("connected", (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link where user_id = $1", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_list where user_id = $1 and chosen", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", item));

        // another account: what belonged to the old one goes, the items stay
        await w.Kit.SqlAsync("update outside_accounts set state = 'needs_reconnect' where user_id = $1", w.Ben.Id);
        Assert.True((await w.ConnectAsync(w.Ben, "acc-other", "Elsewhere")).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link where user_id = $1", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", item));
    }

    [Fact]
    public async Task An_old_token_of_a_person_who_has_a_live_row_already_is_queued_for_revoking_unless_it_is_the_live_token()
    {
        await using var w = await GoogleWorld.StartAsync();
        var store = w.Svc<OutsideStore>();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-anna", "Mine")).Ok);
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        var liveBen = (await store.GetAsync(w.Ben.Id, GoogleProvider.Name))!.RefreshToken!;
        // Anna: an old row with ANOTHER token; Ben: an old row that holds the very token that is live
        await OldConnectionAsync(w, w.Anna.Id, "list-anna-old", "refresh-anna-old", "access-anna-old");
        await OldConnectionAsync(w, w.Ben.Id, "list-ben-old", liveBen, "access-ben-old");

        var moved = await w.Svc<GoogleMove>().RunAsync();

        Assert.Equal(0, moved.Connected);
        Assert.Equal(1, moved.OldTokensQueued);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_connection"));
        Assert.Equal("connected", (await store.GetAsync(w.Anna.Id, GoogleProvider.Name))!.State);                          // the live rows are as they were
        Assert.Equal("acc-anna-list-1", (await store.GetAsync(w.Anna.Id, GoogleProvider.Name))!.Label);
        Assert.Equal(liveBen, (await store.GetAsync(w.Ben.Id, GoogleProvider.Name))!.RefreshToken);
        var due = await store.DueRevokesAsync(10);
        var row = Assert.Single(due);                                                                                       // the old token of Anna is not lost; Ben's would have ended his live grant
        Assert.Equal("refresh-anna-old", row.Token);
        Assert.Equal(w.Anna.Id, row.UserId);
    }

    [Fact]
    public async Task A_queued_revoke_of_a_person_who_is_connected_after_the_move_is_dropped_and_counted_the_others_move()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        // Anna is connected (her old row moves as live) and has a revoke waiting from an earlier connection; Ben only has a revoke waiting
        await OldConnectionAsync(w, w.Anna.Id, "list-anna", "refresh-anna", "access-anna");
        await w.Kit.SqlAsync("insert into google_revoke_queue (user_id, token_enc) values ($1, $2)", w.Anna.Id, Old(w, "older-token-of-anna", w.Anna.Id));
        await w.Kit.SqlAsync("insert into google_revoke_queue (user_id, token_enc) values ($1, $2)", w.Ben.Id, Old(w, "old-token-of-ben", w.Ben.Id));

        var moved = await w.Svc<GoogleMove>().RunAsync();

        Assert.Equal(1, moved.Connected);
        Assert.Equal(1, moved.Revokes);
        Assert.Equal(1, moved.RevokesDropped);
        var due = await w.Svc<OutsideStore>().DueRevokesAsync(10);
        Assert.Equal("old-token-of-ben", Assert.Single(due).Token);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_revoke_queue"));
    }

    [Fact]
    public async Task A_connected_person_without_a_sync_row_gets_one_again_and_a_forget_of_everyone_takes_both_halves_together()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-anna", "Mine")).Ok);
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        // a disconnect that stopped between its two removals: the sync row is gone, the connection stays
        await w.Kit.SqlAsync("delete from google_sync where user_id = $1", w.Anna.Id);
        Assert.Contains(w.Anna.Id, await w.Store.DuePeopleAsync(10));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_sync where user_id = $1", w.Anna.Id));

        await w.Svc<GoogleAccounts>().ForgetEveryoneAsync(default);

        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_sync"));
        Assert.Empty(await w.Store.DuePeopleAsync(10));
    }

    [Fact]
    public async Task A_connection_without_an_account_label_keeps_no_token_and_its_refresh_token_is_queued_for_revoking_at_once()
    {
        await using var w = await GoogleWorld.StartAsync();
        await OldConnectionAsync(w, w.Ben.Id, null, "refresh-ben", "access-ben");

        var moved = await w.Svc<GoogleMove>().RunAsync();

        Assert.Equal(1, moved.ConnectAgain);
        Assert.Equal(1, moved.OldTokensQueued);
        var row = (await w.Svc<OutsideStore>().GetAsync(w.Ben.Id, GoogleProvider.Name))!;
        Assert.StartsWith(GoogleMove.PlaceholderPrefix, row.Label);
        Assert.Equal("needs_reconnect", row.State);
        Assert.Null(row.RefreshToken);                                                                                  // nothing is kept that a later connect could be confused with
        Assert.Null(row.AccessToken);
        var due = Assert.Single(await w.Svc<OutsideStore>().DueRevokesAsync(10));
        Assert.Equal("refresh-ben", due.Token);
        Assert.Equal(w.Ben.Id, due.UserId);
    }

    [Fact]
    public async Task Connecting_the_real_account_over_the_placeholder_of_a_moved_connection_without_a_label_keeps_the_lists_and_links()
    {
        await using var w = await GoogleWorld.StartAsync();
        await OldConnectionAsync(w, w.Ben.Id, null, "refresh-ben", "access-ben");                                       // no account label: the move gives it a placeholder
        await w.Svc<GoogleMove>().RunAsync();
        Assert.StartsWith(GoogleMove.PlaceholderPrefix, (await w.Svc<OutsideStore>().GetAsync(w.Ben.Id, GoogleProvider.Name))!.Label);
        var area = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Mine', 'list')", area, w.Ben.Id);
        var list = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into google_list (id, user_id, google_id, title, area_id, chosen) values ($1, $2, 'acc-ben-list-1', 'Mine', $3, true)", list, w.Ben.Id, area);
        var item = await w.ItemAsync(w.Ben.Id, area, "Bread");
        await w.Kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) values ($1, $2, $3, 'task-1', 'h')", item, w.Ben.Id, list);

        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        Assert.Equal("acc-ben-list-1", (await w.Svc<OutsideStore>().GetAsync(w.Ben.Id, GoogleProvider.Name))!.Label);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link where user_id = $1", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_list where user_id = $1 and chosen", w.Ben.Id));

        // the label is a real account now: another account goes the usual way
        Assert.True((await w.ConnectAsync(w.Ben, "acc-other", "Elsewhere")).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link where user_id = $1", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", item));
    }

    [Fact]
    public async Task The_move_runs_when_the_old_flow_table_is_gone()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        await w.Kit.SqlAsync("drop table google_oauth_flow");
        await OldConnectionAsync(w, w.Anna.Id, "list-anna", "refresh-anna", "access-anna");
        var moved = await w.Svc<GoogleMove>().RunAsync();
        Assert.Equal(1, moved.Connected);
    }

    [Fact]
    public async Task A_person_who_ended_the_connection_after_the_move_does_not_come_back()
    {
        await using var w = await GoogleWorld.StartAsync();
        await OldConnectionAsync(w, w.Anna.Id, "list-anna", "refresh-anna", "access-anna");
        await w.Svc<GoogleMove>().RunAsync();
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectGoogle>(), new None())).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        // the next start runs the move again: the old table is empty, nothing is brought back
        Assert.False((await w.Svc<GoogleMove>().RunAsync()).Any);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
    }
}
