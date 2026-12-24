using System.Net;
using System.Reflection;
using System.Text;
using Base.Accounts;
using Base.Service;
using Base.Web;
using Todo.Google;

namespace Todo.Tests;

/// <summary>The two steps of the guided setup (GoogleSetup), the guide page /settings/google/setup, and the upload that leads on from it. Looking at the pages is done by eye, not here.</summary>
public class GoogleSetupTests
{
    private const string Id = "standin-1234567890abcdef.apps.googleusercontent.com";
    private const string Good = $$$"""{"web":{"client_id":"{{{Id}}}","project_id":"p","client_secret":"GOCSPX-test-only-0001","redirect_uris":["http://localhost/outside/google/callback"]}}""";

    private static SetupStep Step(string key) => GoogleSetup.Steps.Single(s => s.Key == key);

    /// <summary>The base builds a SetupCall for a check (its constructor is the base's own); a test builds the same one.</summary>
    private static async Task<bool> CheckAsync(GoogleWorld w, Func<SetupCall, ValueTask<bool>> check, (Guid Id, string Token)? person)
    {
        var caller = person is { } p ? await w.CallerOfAsync(p.Token) : null;
        var call = (SetupCall)Activator.CreateInstance(typeof(SetupCall), BindingFlags.NonPublic | BindingFlags.Instance, null, [w.Services, CancellationToken.None, caller], null)!;
        await using (call) return await check(call);
    }

    private static Task<bool> DoneAsync(GoogleWorld w, string key, (Guid Id, string Token)? person) => CheckAsync(w, Step(key).Done!, person);

    [Fact]
    public void The_steps_are_declared_as_asked()
    {
        var app = Step("outside-google");
        Assert.Equal(SetupScope.App, app.Scope);
        Assert.True(app.MaySkip); Assert.True(app.HasForm);
        Assert.Equal(OutsidePaths.Guide("google"), app.Link);
        Assert.Equal(["outside-google", "google-connect"], GoogleSetup.Steps.Select(s => s.Key));
        var person = Step("google-connect");
        Assert.Equal(SetupScope.Person, person.Scope);
        Assert.Equal("items.write", person.Permission);
        Assert.Equal("/settings/google", person.Link);
        Assert.Equal(2, TodoHost.Options.Setup!.Count);
    }

    [Fact]
    public async Task The_administrators_step_is_done_when_the_client_is_stored()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        Assert.False(await DoneAsync(w, "outside-google", null));
        await w.Svc<OutsideStore>().SetClientAsync(GoogleProvider.Name, Id, "GOCSPX-test-only-0001");
        Assert.True(await DoneAsync(w, "outside-google", null));
    }

    [Fact]
    public async Task The_persons_step_applies_with_a_client_and_is_done_with_a_linked_list_and_a_first_sync()
    {
        await using var w = await GoogleWorld.StartAsync();       // the stand-in has stored a client
        var applies = Step("google-connect").Applies!;
        Assert.True(await CheckAsync(w, applies, w.Ben));
        Assert.False(await DoneAsync(w, "google-connect", w.Ben));          // not connected

        Assert.True((await w.ConnectAsync(w.Ben, "ben@example.com", "Einkauf")).Ok);
        await w.Kit.SqlAsync("update google_sync set last_sync_at = null where user_id = $1", w.Ben.Id);
        Assert.False(await DoneAsync(w, "google-connect", w.Ben));          // connected, no list chosen, no sync

        await w.LinkAsync(w.Ben, "Einkauf");
        await w.Kit.SqlAsync("update google_sync set last_sync_at = null where user_id = $1", w.Ben.Id);
        Assert.False(await DoneAsync(w, "google-connect", w.Ben));          // a list, but no sync yet

        await w.Kit.SqlAsync("update google_sync set last_sync_at = now() where user_id = $1", w.Ben.Id);
        Assert.True(await DoneAsync(w, "google-connect", w.Ben));
        Assert.False(await DoneAsync(w, "google-connect", w.Anna));         // another person's connection is not hers
    }

    [Fact]
    public async Task The_persons_step_does_not_apply_without_a_client()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        Assert.False(await CheckAsync(w, Step("google-connect").Applies!, w.Ben));
    }

    [Fact]
    public async Task The_base_guide_is_for_administrators_and_shows_the_callback_and_the_drop()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        var guide = OutsidePaths.Guide("google");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(w.Kit.Get(guide, w.Ben.Token))).StatusCode);
        var res = await w.Http.SendAsync(w.Kit.Get(guide, w.Anna.Token));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        foreach (var id in new[] { "og-1", "og-2", "og-3", "og-4", "og-5" }) Assert.Contains("id=\"" + id + "\"", html);
        Assert.Contains("http://localhost/outside/google/callback", html.Replace("<wbr>", ""));      // the base lets a long address break
        Assert.Contains("https://console.cloud.google.com/auth/clients/create", html);
        Assert.Contains("action=\"" + OutsidePaths.ClientUpload("google") + "?from=guide\"", html);
        // opened from the setup, the drop keeps the key and the guide brings the skip
        var framed = await (await w.Http.SendAsync(w.Kit.Get(guide + "?setup=outside-google", w.Anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("from=guide&amp;setup=outside-google", framed);
        Assert.Contains("name=\"do\" value=\"skip\"", framed);
        Assert.DoesNotContain("value=\"skip\"", html);
    }

    [Fact]
    public async Task The_admin_card_offers_the_base_guide_only_while_there_is_no_client()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        var card = "href=\"" + OutsidePaths.Guide("google") + "\"";
        Assert.Contains(card, await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Anna.Token))).Content.ReadAsStringAsync());
        Assert.DoesNotContain(card, await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Ben.Token))).Content.ReadAsStringAsync());
        await w.Svc<OutsideStore>().SetClientAsync(GoogleProvider.Name, Id, "GOCSPX-test-only-0001");
        var stored = await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Anna.Token))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(card, stored);
        Assert.DoesNotContain("action=\"/settings/google/client", stored);               // no drop of its own any more
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("?setup=outside-google", "?setup=outside-google")]
    public async Task The_old_guide_address_leads_to_the_base_guide(string query, string kept)
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        var res = await w.Http.SendAsync(w.Kit.Get("/settings/google/setup" + query, w.Anna.Token));
        Assert.Equal(HttpStatusCode.SeeOther, res.StatusCode);
        Assert.Equal(OutsidePaths.Guide("google") + kept, res.Headers.Location?.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(w.Kit.Get("/settings/google/setup", w.Ben.Token))).StatusCode);
    }

    [Fact]
    public async Task The_old_upload_address_is_gone()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        var res = await w.Http.SendAsync(w.Kit.Get("/settings/google/client", w.Anna.Token));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    private static async Task<HttpResponseMessage> UploadAsync(GoogleWorld w, string query, string content)
    {
        var caller = await w.CallerOfAsync(w.Anna.Token);
        var body = new MultipartFormDataContent
        {
            { new StringContent(caller.FormToken), "_token" },
            { new StringContent("outside.client"), StepUpRule.ButtonField },
            { new StringContent(content, Encoding.UTF8, "application/json"), "file", "client.json" },
        };
        var req = new HttpRequestMessage(HttpMethod.Post, OutsidePaths.ClientUpload("google") + query) { Content = body };
        req.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), false) + "=" + w.Anna.Token);
        req.Headers.Add("Origin", "http://localhost");
        return await w.Http.SendAsync(req);
    }

    private static string Location(HttpResponseMessage r) => r.Headers.Location?.ToString() ?? "";

    [Fact]
    public async Task An_upload_from_the_guide_leads_on_in_the_setup_or_back_to_the_guide()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        var bad = await UploadAsync(w, "?from=guide&setup=outside-google", "not json");
        Assert.Equal(HttpStatusCode.SeeOther, bad.StatusCode);
        Assert.Equal(OutsidePaths.Guide("google") + "?outside_error=outside.file_json&setup=outside-google", Location(bad));
        var badNoKey = await UploadAsync(w, "?from=guide", "not json");
        Assert.Equal(OutsidePaths.Guide("google") + "?outside_error=outside.file_json", Location(badNoKey));
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));

        var ok = await UploadAsync(w, "?from=guide&setup=outside-google", Good);
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("/setup/steps?after=outside-google", Location(ok));
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_clients"));
        Assert.True(await DoneAsync(w, "outside-google", null));
    }

    [Fact]
    public async Task An_upload_stores_the_return_addresses_with_the_client_and_the_card_reads_them()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        Assert.Equal(HttpStatusCode.SeeOther, (await UploadAsync(w, "?from=guide", Good)).StatusCode);
        Assert.Equal("{http://localhost/outside/google/callback}", (string)(await w.Kit.SqlAsync("select redirect_uris::text from outside_clients where provider = 'google'"))!);
        var view = await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleClient>(), new Base.Service.None());
        Assert.Equal(["http://localhost/outside/google/callback"], view.Value.RedirectUris);
    }

    [Fact]
    public async Task A_client_entered_by_hand_has_no_return_addresses()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        await w.Svc<OutsideStore>().SetClientAsync(GoogleProvider.Name, Id, "GOCSPX-test-only-0001");
        var view = await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleClient>(), new Base.Service.None());
        Assert.True(view.Value.Present);
        Assert.Empty(view.Value.RedirectUris);
    }

    [Fact]
    public async Task Migration_017_copies_the_return_addresses_where_the_base_has_none_and_drops_the_table()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        Assert.True(await w.Kit.SqlAsync("select to_regclass('google_client_file')::text") is null or DBNull);                  // the start ran it: the table is gone
        var sql = await new StreamReader(typeof(Todo.TodoHost).Assembly.GetManifestResourceStream("migrations/todo/017_google_client_file_to_base.sql")!).ReadToEndAsync();
        var store = w.Svc<OutsideStore>();
        const string create = "create table google_client_file (id smallint primary key check (id = 1), redirect_uris text[] not null default '{}')";

        // a client by hand (null) takes the list of the old table
        await store.SetClientAsync(GoogleProvider.Name, Id, "GOCSPX-test-only-0001");
        await w.Kit.SqlAsync(create + "; insert into google_client_file values (1, '{http://localhost/outside/google/callback}')");
        await w.Kit.SqlAsync(sql);
        Assert.Equal("{http://localhost/outside/google/callback}", (string)(await w.Kit.SqlAsync("select redirect_uris::text from outside_clients where provider = 'google'"))!);
        Assert.True(await w.Kit.SqlAsync("select to_regclass('google_client_file')::text") is null or DBNull);

        // the base's own list is not overwritten
        await store.SetClientAsync(GoogleProvider.Name, Id, "GOCSPX-test-only-0001", ["https://app.example.com/outside/google/callback"]);
        await w.Kit.SqlAsync(create + "; insert into google_client_file values (1, '{http://localhost/outside/google/callback}')");
        await w.Kit.SqlAsync(sql);
        Assert.Equal("{https://app.example.com/outside/google/callback}", (string)(await w.Kit.SqlAsync("select redirect_uris::text from outside_clients where provider = 'google'"))!);

        // an empty list stays unknown (null), and no client at all is no error
        await store.SetClientAsync(GoogleProvider.Name, Id, "GOCSPX-test-only-0001");
        await w.Kit.SqlAsync(create + "; insert into google_client_file values (1, '{}')");
        await w.Kit.SqlAsync(sql);
        Assert.True(await w.Kit.SqlAsync("select redirect_uris::text from outside_clients where provider = 'google'") is null or DBNull);
        await w.Kit.SqlAsync("delete from outside_clients; " + create + "; insert into google_client_file values (1, '{http://localhost/x}')");
        await w.Kit.SqlAsync(sql);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));
    }
}
