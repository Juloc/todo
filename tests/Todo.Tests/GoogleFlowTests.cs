using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Todo.Google;

namespace Todo.Tests;

/// <summary>
/// The connect flow and the token store (docs/GOOGLE-SYNC.md, section 4) against a real PostgreSQL and the stand-in: the state and the Lax cookie, PKCE, the binding to the person's own session, tokens
/// encrypted and bound to their owner, revoke on disconnect and on deleting a person, the one-account-one-person rule, and the guards of the stand-in itself.
/// </summary>
public class GoogleFlowTests
{
    [Fact]
    public async Task Connect_needs_the_own_origin_a_session_and_the_forms_token()
    {
        await using var w = await GoogleWorld.StartAsync();
        var caller = await w.CallerOfAsync(w.Anna.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna.Token, caller.FormToken, origin: false)).StatusCode);          // no Origin
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna.Token, null)).StatusCode);                                      // no token
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna.Token, "not-the-token")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.PostConnectAsync("", caller.FormToken)).StatusCode);                                 // no session
        Assert.Equal(0, await w.CountAsync("select count(*) from google_oauth_flow"));
        Assert.Equal(HttpStatusCode.OK, (await w.PostConnectAsync(w.Anna.Token, caller.FormToken)).StatusCode);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_oauth_flow"));
    }

    [Fact]
    public async Task Connect_sends_one_scope_PKCE_and_a_state_that_is_stored_only_as_a_hash_with_a_Lax_cookie()
    {
        await using var w = await GoogleWorld.StartAsync();
        var caller = await w.CallerOfAsync(w.Anna.Token);
        var res = await w.PostConnectAsync(w.Anna.Token, caller.FormToken);
        var url = new Uri("http://localhost" + GoogleWorld.Href(await res.Content.ReadAsStringAsync()));
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(GoogleScopes.Tasks, q["scope"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.False(string.IsNullOrEmpty(q["code_challenge"]));
        Assert.Equal("http://localhost/google/callback", q["redirect_uri"]);
        var state = q["state"]!;
        Assert.True(state.Length >= 40);
        Assert.Equal(state, GoogleWorld.FlowCookie(res));
        Assert.Contains("samesite=lax", string.Join(';', res.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_oauth_flow where state_hash = $1", GoogleFlow.StateHash(state)));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_oauth_flow where state_hash = $1", state));          // never the state itself
        // the verifier is encrypted, not the challenge's source in the clear
        var stored = (string)(await w.Kit.SqlAsync("select verifier_enc from google_oauth_flow"))!;
        Assert.DoesNotContain(q["code_challenge"]!, stored);
    }

    [Fact]
    public async Task A_callback_from_another_browser_spends_the_flow_and_keeps_no_code()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Stand.List("acc", "L");
        w.Stand.Account = "acc";
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        // no cookie, a wrong cookie: the browser that returns is not the one that began
        Assert.Contains("google.flow", GoogleWorld.Href(await (await w.CallbackAsync($"code={code}&state={state}", null)).Content.ReadAsStringAsync()));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_oauth_flow"));                                          // spent at the first look
        // the right cookie afterwards finds nothing: it cannot be replayed
        Assert.Contains("google.flow", GoogleWorld.Href(await (await w.CallbackAsync($"code={code}&state={state}", cookie)).Content.ReadAsStringAsync()));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_oauth_flow where code_enc is not null"));
        Assert.False((await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None())).Ok);
    }

    [Fact]
    public async Task A_refusal_by_the_person_at_google_or_a_missing_code_spends_the_flow()
    {
        await using var w = await GoogleWorld.StartAsync();
        var (state, _, cookie, _) = await w.BeginAsync(w.Anna);
        var res = await w.CallbackAsync($"error=access_denied&state={state}", cookie);
        Assert.Contains("google.denied", GoogleWorld.Href(await res.Content.ReadAsStringAsync()));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_oauth_flow"));
        var (state2, _, cookie2, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync($"state={state2}", cookie2);                                                                      // no code
        Assert.Equal(0, await w.CountAsync("select count(*) from google_oauth_flow"));
    }

    [Fact]
    public async Task The_finish_step_belongs_to_the_session_that_began_it()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Stand.List("acc", "L");
        w.Stand.Account = "acc";
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync($"code={code}&state={state}", cookie);
        // another person, and the same person in another session, find nothing to finish
        Assert.Equal(404, (await w.RunAsync(w.Ben.Token, w.Svc<FinishGoogle>(), new None())).Error!.Status);
        var sessions = w.Services.GetRequiredService<SessionStore>();
        var second = await sessions.CreateAsync(w.Anna.Id, "192.0.2.8", "second device");
        Assert.Equal(404, (await w.RunAsync(second, w.Svc<FinishGoogle>(), new None())).Error!.Status);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_connection"));
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None())).Ok);                                    // the right session finishes it
        Assert.False((await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None())).Ok);                                   // and only once
    }

    [Fact]
    public async Task The_code_and_the_tokens_are_encrypted_and_bound_to_their_owner()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Stand.List("acc", "L");
        w.Stand.Account = "acc";
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync($"code={code}&state={state}", cookie);
        Assert.DoesNotContain(code, (string)(await w.Kit.SqlAsync("select code_enc from google_oauth_flow"))!);
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None())).Ok);

        var refresh = w.Stand.Refresh.Keys.Single();
        var stored = (string)(await w.Kit.SqlAsync("select refresh_token_enc from google_connection"))!;
        Assert.DoesNotContain(refresh, stored);
        Assert.DoesNotContain(w.Stand.Access.Keys.Single(), (string)(await w.Kit.SqlAsync("select access_token_enc from google_connection"))!);
        Assert.Equal(refresh, (await w.Store.GetConnectionAsync(w.Anna.Id))!.RefreshToken);
        // a value copied into another person's row does not open as theirs
        var box = w.Services.GetRequiredService<SecretBox>();
        Assert.Equal(refresh, box.Decrypt(Convert.FromBase64String(stored), w.Anna.Id));
        Assert.Null(box.Decrypt(Convert.FromBase64String(stored), w.Ben.Id));
        // the card shows no token and no account label
        var card = await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None());
        Assert.DoesNotContain(refresh, System.Text.Json.JsonSerializer.Serialize(card.Value));
    }

    [Fact]
    public async Task PKCE_is_checked_by_the_exchange_a_wrong_verifier_is_refused()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Stand.List("acc", "L");
        w.Stand.Account = "acc";
        var (_, code, _, _) = await w.BeginAsync(w.Anna);
        var client = w.Svc<GoogleClient>();
        var e = await Assert.ThrowsAsync<GoogleException>(() => client.ExchangeCodeAsync("standin-client", "standin-secret", code, "http://localhost/google/callback", Pkce.NewVerifier(), default));
        Assert.Equal(GoogleFailure.InvalidGrant, e.Failure);
    }

    [Fact]
    public async Task Another_scope_than_the_one_asked_for_is_refused_and_the_grant_revoked()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Stand.GrantedScope = GoogleScopes.Tasks + " https://www.googleapis.com/auth/calendar";
        var r = await w.ConnectAsync(w.Anna, "acc", "L");
        Assert.Equal("google.scope", r.Error!.Code);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_connection"));
        Assert.Contains(w.Stand.Refresh.Keys.Single(), w.Stand.Revoked);
    }

    [Fact]
    public async Task One_google_account_belongs_to_one_person_and_the_refusal_revokes_nothing()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc", "Groceries")).Ok);
        var r = await w.ConnectAsync(w.Ben, "acc");                                                                              // the same Google account
        Assert.Equal("google.account_in_use", r.Error!.Code);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_connection"));
        Assert.Empty(w.Stand.Revoked);                                                                                           // Google revokes by grant: Anna's would die with it
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);                                                         // another account works
    }

    [Fact]
    public async Task Disconnect_revokes_at_google_forgets_every_row_and_keeps_the_items()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc", "Groceries")).Ok);
        var area = await w.LinkAsync(w.Anna, "Groceries");
        var item = await w.ItemAsync(w.Anna.Id, area, "Milk");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link"));
        var refresh = w.Stand.Refresh.Keys.Single();

        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectGoogle>(), new None())).Ok);
        Assert.Contains(refresh, w.Stand.Revoked);
        foreach (var table in new[] { "google_connection", "google_list", "google_link", "google_outbox", "google_log" })
            Assert.Equal(0, await w.CountAsync($"select count(*) from {table}"));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", item));                                    // Todo's items stay
        Assert.Single(w.ListOf("acc", "Groceries").Tasks);                                                                       // and so do Google's tasks
    }

    [Fact]
    public async Task A_revoke_that_google_did_not_answer_stays_queued_and_is_tried_again_an_invalid_token_counts_as_done()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc", "Groceries")).Ok);
        var refresh = w.Stand.Refresh.Keys.Single();
        w.Stand.FailRevoke = 503;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectGoogle>(), new None())).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_connection"));
        Assert.DoesNotContain(refresh, w.Stand.Revoked);                                                                         // Google did not answer: the token is NOT forgotten
        Assert.Equal(1, await w.CountAsync("select count(*) from google_revoke_queue where attempts = 1"));
        await w.Svc<GoogleSyncWorker>().RoundAsync(default);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_revoke_queue"));                                         // backed off: not due yet
        await w.Kit.SqlAsync("update google_revoke_queue set next_at = now()");
        await w.Svc<GoogleSyncWorker>().RoundAsync(default);
        Assert.Contains(refresh, w.Stand.Revoked);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_revoke_queue"));
        // an invalid token (Google says 400) is as good as revoked
        await w.Svc<GoogleStore>().QueueRevokeAsync(w.Ben.Id, "not-a-token-google-knows");
        await w.Svc<GoogleSyncWorker>().RoundAsync(default);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_revoke_queue"));
    }

    [Fact]
    public async Task Another_account_for_the_same_person_queues_the_old_grant_and_drops_the_old_lists()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-one", "Groceries")).Ok);
        var first = w.Stand.Refresh.Keys.Single();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-two", "Work")).Ok);
        Assert.Contains(first, w.Stand.Revoked);                                                                                 // the old grant is revoked, not just overwritten
        Assert.Equal(0, await w.CountAsync("select count(*) from google_revoke_queue"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_list"));
        Assert.Equal("Work", await w.ScalarAsync<string>("select title from google_list"));
        // the same account again is a refresh of the same grant: nothing is revoked
        var second = w.Stand.Refresh.Keys.Single(k => k != first);
        Assert.True((await w.ConnectAsync(w.Anna, "acc-two")).Ok);
        Assert.DoesNotContain(second, w.Stand.Revoked);
    }

    [Fact]
    public async Task When_google_does_not_say_which_account_it_is_nothing_is_kept_and_the_grant_is_revoked()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Stand.Account = "acc-empty";                                                                                           // an account with no list: the default list cannot be read
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync($"code={code}&state={state}", cookie);
        var r = await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None());
        Assert.Equal("google.account_unknown", r.Error!.Code);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_connection"));
        Assert.Contains(w.Stand.Refresh.Keys.Single(), w.Stand.Revoked);
    }

    [Fact]
    public async Task Deleting_a_person_queues_their_token_and_the_worker_revokes_it()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        var refresh = w.Stand.Refresh.Keys.Single();
        await w.Kit.SqlAsync("delete from users where id = $1", w.Ben.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_revoke_queue"));
        Assert.DoesNotContain(refresh, (string)(await w.Kit.SqlAsync("select token_enc from google_revoke_queue"))!);            // still encrypted in the queue
        await w.Svc<GoogleSyncWorker>().RoundAsync(default);
        Assert.Contains(refresh, w.Stand.Revoked);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_revoke_queue"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_connection"));
    }

    [Fact]
    public async Task The_stand_in_does_not_exist_without_its_switch_and_answers_only_to_local_host_names()
    {
        await using (var off = await GoogleWorld.StartAsync(standIn: false))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await off.Http.GetAsync("/standin/google/auth?x=1")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await off.Http.PostAsync("/standin/google/token", new FormUrlEncodedContent([]))).StatusCode);
            Assert.False(off.Services.GetRequiredService<GoogleStandInGuard>().On);
        }
        await using var on = await GoogleWorld.StartAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await on.Http.GetAsync("/standin/google/auth")).StatusCode);                  // there, and picky
        var foreign = new HttpRequestMessage(HttpMethod.Get, "/standin/google/auth");
        foreign.Headers.Host = "example.com";
        Assert.Equal(HttpStatusCode.NotFound, (await on.Http.SendAsync(foreign)).StatusCode);
        // no token, no tasks
        Assert.Equal(HttpStatusCode.Unauthorized, (await on.Http.GetAsync("/standin/google/tasks/v1/users/@me/lists")).StatusCode);
    }

    [Fact]
    public async Task While_the_stand_in_is_on_a_real_client_cannot_be_saved_and_a_stand_in_client_can()
    {
        await using var w = await GoogleWorld.StartAsync();
        var real = await w.RunAsync(w.Anna.Token, w.Svc<SaveGoogleClient>(), new GoogleClientInput("1234-real.apps.googleusercontent.com", "real-secret-value"));
        Assert.Equal("google.standin_client", real.Error!.Code);
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<SaveGoogleClient>(), new GoogleClientInput("standin-other", "standin-secret"))).Ok);
        // only an administrator enters the client; the secret is stored encrypted
        Assert.Equal(403, (await w.RunAsync(w.Ben.Token, w.Svc<SaveGoogleClient>(), new GoogleClientInput("standin-x", "y"))).Error!.Status);
        Assert.DoesNotContain("standin-secret", (string)(await w.Kit.SqlAsync("select client_secret_enc from google_client"))!);
    }
}
