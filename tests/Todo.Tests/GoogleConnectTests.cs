using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Base.Ui;
using System.Net;
using Base.Accounts;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Todo.Google;

namespace Todo.Tests;

/// <summary>
/// The connect of a Google account on the base's outside accounts (docs/GOOGLE-SYNC.md, section 4): the base's doors and tokens are tested in the base; here is what Todo adds around them. It starts the sync, reads the lists, forgets its own rows when the
/// account ends, and keeps no route of its own under <c>/google/</c> any more.
/// </summary>
public class GoogleConnectTests
{
    [Fact]
    public async Task Connect_is_the_bases_door_with_one_scope_and_lands_on_the_google_page()
    {
        await using var w = await GoogleWorld.StartAsync();
        var caller = await w.CallerOfAsync(w.Anna.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna.Token, caller.FormToken, origin: false)).StatusCode);          // no Origin
        Assert.Equal(HttpStatusCode.Forbidden, (await w.PostConnectAsync(w.Anna.Token, null)).StatusCode);                                      // no token
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.PostConnectAsync("", caller.FormToken)).StatusCode);                                 // no session
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_flows"));
        var res = await w.PostConnectAsync(w.Anna.Token, caller.FormToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var url = new Uri("http://localhost" + new Uri(GoogleWorld.Href(await res.Content.ReadAsStringAsync())).PathAndQuery);
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(GoogleScopes.Tasks, q["scope"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("http://localhost/outside/google/callback", q["redirect_uri"]);
        Assert.Equal(q["state"], GoogleWorld.FlowCookie(res));
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_flows"));

        // Google's way back: the person lands on the Google page, which finishes it
        w.OAuth.Account = "acc";
        w.Stand.List("acc", "L");
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        var back = GoogleWorld.Href(await (await w.CallbackAsync($"code={code}&state={state}", cookie)).Content.ReadAsStringAsync());
        Assert.Equal("/settings/google?outside=google&result=ready", back);
    }

    [Fact]
    public async Task Connect_needs_the_permission_to_change_items_the_provider_names()
    {
        await using var w = await GoogleWorld.StartAsync();
        var provider = w.Svc<OutsideRegistry>().Find(GoogleProvider.Name)!;
        Assert.Equal("items.write", provider.Permission);
        Assert.Equal([GoogleScopes.Tasks], provider.Scopes);
        Assert.Equal("/settings/google", provider.ReturnPath);
    }

    [Fact]
    public async Task The_finish_step_belongs_to_the_session_that_began_it_and_works_once()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Stand.List("acc", "L");
        w.OAuth.Account = "acc";
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync($"code={code}&state={state}", cookie);
        // another person, and the same person in another session, find nothing to finish
        Assert.Equal(404, (await w.RunAsync(w.Ben.Token, w.Svc<FinishGoogle>(), new None())).Error!.Status);
        var second = await w.Services.GetRequiredService<SessionStore>().CreateAsync(w.Anna.Id, "192.0.2.8", "second device");
        Assert.Equal(404, (await w.RunAsync(second, w.Svc<FinishGoogle>(), new None())).Error!.Status);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_sync"));
        // the card says "one step left" to the session that began it, to nobody else
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None())).Value.FlowWaiting);
        Assert.False((await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.FlowWaiting);
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None())).Ok);                                      // the right session finishes it
        Assert.False((await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None())).Ok);                                     // and only once
    }

    [Fact]
    public async Task Finishing_starts_the_sync_reads_the_lists_and_writes_one_log_line_and_the_card_shows_no_token()
    {
        await using var w = await GoogleWorld.StartAsync();
        var done = await w.ConnectAsync(w.Anna, "acc", "Groceries", "Errands");
        Assert.Equal(2, done.Value);
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_accounts where provider = 'google' and state = 'connected'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_sync where user_id = $1 and next_sync_at <= now()", w.Anna.Id));
        Assert.Equal(2, await w.CountAsync("select count(*) from google_list where user_id = $1", w.Anna.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'connected'"));
        var card = (await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None())).Value;
        Assert.Equal("connected", card.Status);
        Assert.False(card.FlowWaiting);
        var shown = System.Text.Json.JsonSerializer.Serialize(card);
        Assert.DoesNotContain(w.OAuth.Refresh.Keys.Single(), shown);
        Assert.DoesNotContain("acc-list", shown);                                                                                  // no account label
        Assert.Equal("none", (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
        Assert.Equal(OutsideWayKind.Ready, (await w.RunAsync(w.Ben.Token, w.Svc<ReadOutsideWay>(), new OutsideProviderInput("google"))).Value.Kind);
    }

    [Fact]
    public async Task One_google_account_belongs_to_one_person_and_the_refusal_keeps_nothing_of_Todos_either()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc", "Groceries")).Ok);
        var r = await w.ConnectAsync(w.Ben, "acc");                                                                                // the same Google account
        Assert.Equal("outside.account_in_use", r.Error!.Code);
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_sync where user_id = $1", w.Ben.Id));
        Assert.Empty(w.OAuth.Revoked);                                                                                             // Google revokes by grant: Anna's would die with it
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);                                                           // another account works
    }

    [Fact]
    public async Task Disconnect_forgets_every_row_of_Todo_and_the_base_revokes_the_grant_and_the_items_stay()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc", "Groceries")).Ok);
        var area = await w.LinkAsync(w.Anna, "Groceries");
        var item = await w.ItemAsync(w.Anna.Id, area, "Milk");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link"));
        var refresh = w.OAuth.Refresh.Keys.Single();

        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectGoogle>(), new None())).Ok);
        Assert.Contains(refresh, w.OAuth.Revoked);
        foreach (var table in new[] { "outside_accounts", "google_sync", "google_list", "google_link", "google_outbox", "google_log" })
            Assert.Equal(0, await w.CountAsync($"select count(*) from {table}"));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", item));                                      // Todo's items stay
        Assert.Single(w.ListOf("acc", "Groceries").Tasks);                                                                         // and so do Google's tasks
        Assert.Equal("none", (await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
    }

    [Fact]
    public async Task Another_account_for_the_same_person_drops_the_old_lists_and_the_base_revokes_the_old_grant()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-one", "Groceries")).Ok);
        var first = w.OAuth.Refresh.Keys.Single();
        var area = await w.LinkAsync(w.Anna, "Groceries");
        await w.ItemAsync(w.Anna.Id, area, "Milk");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link"));
        Assert.True((await w.ConnectAsync(w.Anna, "acc-two", "Work")).Ok);
        Assert.Contains(first, w.OAuth.Revoked);                                                                                   // the old grant is revoked, not just overwritten
        Assert.Equal(1, await w.CountAsync("select count(*) from google_list"));
        Assert.Equal("Work", await w.ScalarAsync<string>("select title from google_list"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_sync"));                                                    // still connected, the sync goes on
        // the same account again: nothing is dropped
        var second = w.OAuth.Refresh.Keys.Single(k => k != first);
        var area2 = await w.LinkAsync(w.Anna, "Work");
        await w.ItemAsync(w.Anna.Id, area2, "Report");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.True((await w.ConnectAsync(w.Anna, "acc-two")).Ok);
        Assert.DoesNotContain(second, w.OAuth.Revoked);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link"));
    }

    [Fact]
    public async Task When_google_does_not_say_which_account_it_is_nothing_is_kept()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.OAuth.Account = "acc-empty";                                                                                             // an account with no list: the default list cannot be read
        var (state, code, cookie, _) = await w.BeginAsync(w.Anna);
        await w.CallbackAsync($"code={code}&state={state}", cookie);
        var r = await w.RunAsync(w.Anna.Token, w.Svc<FinishGoogle>(), new None());
        Assert.Equal("outside.account_unknown", r.Error!.Code);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_sync"));
        Assert.Contains(w.OAuth.Refresh.Keys.Single(), w.OAuth.Revoked);
    }

    [Fact]
    public async Task Deleting_a_person_queues_their_token_in_the_bases_queue_and_Todos_rows_go()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        var area = await w.LinkAsync(w.Ben, "Mine");
        await w.ItemAsync(w.Ben.Id, area, "Bread");
        Assert.Equal(1, await w.CountAsync("select count(*) from google_outbox where user_id = $1", w.Ben.Id));
        var refresh = w.OAuth.Refresh.Keys.Single();
        await w.Kit.SqlAsync("delete from users where id = $1", w.Ben.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_revoke_queue"));
        Assert.DoesNotContain(refresh, (string)(await w.Kit.SqlAsync("select token_sealed from outside_revoke_queue"))!);           // still sealed in the queue
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_sync"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list"));
        await w.Svc<OutsideRevoker>().RunDueAsync(default);
        Assert.Contains(refresh, w.OAuth.Revoked);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_revoke_queue"));
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("failed")]
    [InlineData("noclient")]
    public async Task The_page_says_in_words_how_a_connect_that_did_not_work_ended(string result)
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var res = await w.Http.SendAsync(w.Kit.Get("/settings/google?outside=google&result=" + result, w.Anna.Token));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("notice danger", html);
        Assert.DoesNotContain("something went wrong", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_connect_button_posts_to_the_bases_door_and_a_card_needing_a_reconnect_says_so()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var none = await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains("action=\"/outside/google/connect\"", none);
        Assert.DoesNotContain("/google/connect\"", none.Replace("/outside/google/connect\"", ""));
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        await w.Kit.SqlAsync("update outside_accounts set state = 'needs_reconnect' where user_id = $1", w.Ben.Id);
        var again = await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains("action=\"/outside/google/connect\"", again);
        Assert.Equal("needs_reconnect", (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
    }

    /// <summary>JulOS as To-Do sees it here: it gives its one Google client to the key of the link.</summary>
    private static async Task<(WebApplication App, string Url)> HubAsync(Func<bool> granted)
    {
        var b = WebApplication.CreateSlimBuilder();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        b.Logging.ClearProviders();
        var app = b.Build();
        app.MapGet("/api/apps/v1/google-client", (HttpContext c) => c.Request.Headers.Authorization == "Bearer " + HubKey
            ? !granted() ? Results.StatusCode(403) : Results.Text("{\"clientId\":\"hub-client.example\",\"clientSecret\":\"hub-secret-for-tests\",\"version\":1}", "application/json") : Results.StatusCode(401));
        await app.StartAsync();
        return (app, app.Urls.First().TrimEnd('/'));
    }

    private const string HubKey = "test-hub-key-0000-aaaa";

    [Fact]
    public async Task With_the_client_of_JulOS_the_page_offers_the_connect_and_without_the_right_it_says_what_is_missing()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var granted = false;
        var (hub, url) = await HubAsync(() => granted);
        await using var _ = hub;
        async Task<string> PageAsync((Guid Id, string Token) who, string query = "") => await (await w.Http.SendAsync(w.Kit.Get("/settings/google" + query, who.Token))).Content.ReadAsStringAsync();
        async Task LinkAsync(params string[] scopes)
        {
            await w.Svc<HubKeyStore>().SaveAsync(url, null, HubKey);
            await w.Kit.SqlAsync("delete from app_connections");
            await w.Kit.SqlAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, key_hash, linked_at) values ($1, $2, 'hub', 'JulOS', $2, $3, $4, now())", Guid.CreateVersion7(), url, scopes, ConnectRules.Hash(HubKey));
        }
        const string connect = "action=\"/outside/google/connect\"", allow = "href=\"/settings/outside/google/allow\"";
        var guide = "href=\"" + OutsidePaths.Guide("google") + "\"";

        // no link and no client: the administrator gets the guide, a member the sentence only
        Assert.Contains(guide, await PageAsync(w.Anna));
        Assert.DoesNotContain(connect, await PageAsync(w.Anna));
        Assert.DoesNotContain(guide, await PageAsync(w.Ben));

        // linked, but not for Google: one key to the right, and nothing to set up by hand
        await LinkAsync("signin");
        Assert.Contains(allow, await PageAsync(w.Anna));
        Assert.DoesNotContain(guide, await PageAsync(w.Anna));
        Assert.DoesNotContain(OutsidePaths.Callback("google"), await PageAsync(w.Anna));
        Assert.DoesNotContain(allow, await PageAsync(w.Ben));
        Assert.DoesNotContain(connect, await PageAsync(w.Ben));

        // with the right the client is JulOS's: everybody can connect, no address to copy, no secret on the page
        granted = true;
        await LinkAsync("signin", "google");
        foreach (var who in new[] { w.Anna, w.Ben })
        {
            var html = await PageAsync(who, "?outside=google&result=allowed");
            Assert.Contains(connect, html);
            Assert.DoesNotContain(allow, html);
            Assert.DoesNotContain(guide, html);
            Assert.DoesNotContain(OutsidePaths.Callback("google"), html);
            Assert.DoesNotContain("hub-secret-for-tests", html);
        }
    }

    [Fact]
    public async Task After_the_connect_every_list_stands_there_ticked_and_one_key_brings_them_in_at_once()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine", "Errands", "Books")).Ok);
        w.Stand.Add(w.ListOf("acc-ben", "Mine"), "Buy milk");
        async Task<string> PageAsync() => await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Ben.Token))).Content.ReadAsStringAsync();
        var first = await PageAsync();
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(first, "name=\"lists\"[^>]* checked").Count);
        Assert.Contains("Sync the lists", first);
        Assert.DoesNotContain("?link=", first);                                             // no choice of an area before the first sync
        Assert.DoesNotContain("/api/live/google", first);

        var ids = new Dictionary<string, string>();
        foreach (var l in (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Lists) ids[l.Title] = l.Id.ToString("D");
        var none = await w.Kit.PostAsync("/settings/google", w.Ben.Token, ("do", "link_all"));
        Assert.Contains("google_error=google.none_ticked", none.Headers.Location!.OriginalString);
        var stranger = await w.Kit.PostAsync("/settings/google", w.Anna.Token, ("do", "link_all"), ("lists", ids["Mine"]));          // another person's list
        Assert.Contains("google_error=", stranger.Headers.Location!.OriginalString);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list where chosen"));

        await w.Services.GetRequiredService<GoogleWake>().WaitAsync(TimeSpan.Zero, default);          // nothing waits
        var posted = await w.Kit.PostAsync("/settings/google", w.Ben.Token, ("do", "link_all"), ("lists", ids["Mine"]), ("lists", ids["Errands"]));
        Assert.Equal("/settings/google", posted.Headers.Location!.OriginalString.Split('?')[0]);
        Assert.True(await w.Services.GetRequiredService<GoogleWake>().WaitAsync(TimeSpan.Zero, default));          // the worker was woken, it does not wait for its tick
        Assert.Equal(["Errands", "Mine"], (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Lists.Where(l => l.Chosen).Select(l => l.AreaName!).Order());
        var working = await PageAsync();
        Assert.Contains("Is being synced now", working);
        Assert.Contains("data-stream=\"/api/live/google\"", working);
        Assert.Contains("?link=" + ids["Books"], working);                                    // the one left out can be linked later, with a choice of the area

        await w.RunSyncAsync(w.Ben.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from item where title = 'Buy milk'"));
        var done = await PageAsync();
        Assert.DoesNotContain("Is being synced now", done);
        Assert.DoesNotContain("data-stream=\"/api/live/google\"", done);
        foreach (var piece in new[] { "google-conn", "google-lists" })
            Assert.Equal(System.Net.HttpStatusCode.OK, (await w.Http.SendAsync(w.Kit.Get("/settings/google/state?piece=" + piece, w.Ben.Token))).StatusCode);
    }

    [Fact]
    public async Task A_connection_whose_access_JulOS_took_away_rests_and_nothing_says_connected()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var granted = true;
        var (hub, url) = await HubAsync(() => granted);
        await using var _ = hub;
        await w.Svc<HubKeyStore>().SaveAsync(url, null, HubKey);
        await w.Kit.SqlAsync("insert into app_connections (id, origin, kind, name, base_url, scopes, key_hash, linked_at) values ($1, $2, 'hub', 'JulOS', $2, '{signin,google}', $3, now())", Guid.CreateVersion7(), url, ConnectRules.Hash(HubKey));
        async Task<string> PageAsync() => await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Ben.Token))).Content.ReadAsStringAsync();
        await w.Svc<OutsideStore>().SetClientAsync(GoogleProvider.Name, "for-the-save-only", "for-the-save-only");          // a connection is saved only beside a client
        Assert.True(await w.Svc<OutsideStore>().SaveAsync(w.Ben.Id, GoogleProvider.Name, "ben@example.com", "refresh", "access", DateTimeOffset.UtcNow.AddHours(1), ""));
        await w.Kit.SqlAsync("delete from outside_clients");
        await w.Kit.SqlAsync("update outside_accounts set hub_client = true, client_id = 'hub-client.example' where user_id = $1", w.Ben.Id);
        await w.Kit.SqlAsync("insert into google_sync (user_id, next_sync_at) values ($1, now() + interval '5 minutes') on conflict (user_id) do nothing", w.Ben.Id);
        Assert.Contains(">Connected<", await PageAsync());

        granted = false;
        await w.Kit.SqlAsync("delete from outside_clients");
        w.Svc<OutsideHubClient>().AskAgain();
        var html = await PageAsync();
        Assert.DoesNotContain(">Connected<", html);
        Assert.Contains("At rest, nothing is synced", html);
        Assert.DoesNotContain("g-sync", html);                                                 // a sync could not work
    }

    [Fact]
    public async Task Back_from_Google_the_last_step_presses_itself()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var (state, code, cookie, _) = await w.BeginAsync(w.Ben);
        Assert.Equal("/settings/google?outside=google&result=ready", GoogleWorld.Href(await (await w.CallbackAsync($"code={code}&state={state}", cookie)).Content.ReadAsStringAsync()));
        var html = await (await w.Http.SendAsync(w.Kit.Get("/settings/google?outside=google&result=ready", w.Ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains("<b-autostart", html);
        Assert.Contains("name=\"do\" value=\"finish\"", html);
    }

    // ---- what is gone ----

    [Fact]
    public async Task No_route_under_google_remains_and_the_old_doors_answer_404()
    {
        await using var w = await GoogleWorld.StartAsync();
        var routes = ((IEndpointRouteBuilder)w.Kit.App).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();
        Assert.NotEmpty(routes);
        Assert.DoesNotContain(routes, r => r.StartsWith("/google", StringComparison.OrdinalIgnoreCase) || r.StartsWith("/standin/google", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("/outside/{provider}/connect", routes);
        Assert.Contains("/outside/{provider}/callback", routes);
        var caller = await w.CallerOfAsync(w.Anna.Token);
        var post = new HttpRequestMessage(HttpMethod.Post, "/google/connect") { Content = new FormUrlEncodedContent([new("_token", caller.FormToken)]) };
        post.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.NotFound, (await w.Http.SendAsync(post)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Http.GetAsync("/google/callback?code=x&state=y")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Http.GetAsync("/standin/google/auth")).StatusCode);
    }

    [Fact]
    public void The_sources_hold_no_route_under_google_and_no_variable_of_the_old_stand_in()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Todo.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories).Select(GoogleLogicTests.Slash).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")).ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("\"/google/", text);
            Assert.DoesNotContain("TODO_GOOGLE_STANDIN", text);
        }
        foreach (var file in Directory.EnumerateFiles(root.FullName, "*.yml", SearchOption.AllDirectories).Select(GoogleLogicTests.Slash).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/") && !f.Contains("/base/")))
            Assert.DoesNotContain("STANDIN", File.ReadAllText(file));
    }
}
