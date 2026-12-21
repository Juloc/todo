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
    public async Task The_guide_page_is_for_administrators_and_shows_five_steps_with_the_callback()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de");
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(w.Kit.Get("/settings/google/setup", w.Ben.Token))).StatusCode);
        var res = await w.Http.SendAsync(w.Kit.Get("/settings/google/setup", w.Anna.Token));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        foreach (var n in new[] { "1. Projekt anlegen", "2. Tasks-API einschalten", "3. Zustimmungsseite", "4. Web-Client anlegen", "5. Datei hier ablegen" }) Assert.Contains(n, html);
        Assert.Contains("http://localhost/outside/google/callback", html);
        Assert.Contains("https://console.cloud.google.com/auth/clients/create", html);
        Assert.Contains("action=\"/settings/google/client?from=guide\"", html);
        Assert.DoesNotContain("eingerichtet.", html);
        // opened from the setup, the drop keeps the key
        var framed = await (await w.Http.SendAsync(w.Kit.Get("/settings/google/setup?setup=google", w.Anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("from=guide&amp;setup=google", framed);
        // and its own "Skip" posts the frame's skip of this step (the frame shows none for a step with a form); without the setup there is none
        Assert.Contains("action=\"/setup/steps\"", framed);
        Assert.Contains("name=\"do\" value=\"skip\"", framed);
        Assert.DoesNotContain("value=\"skip\"", html);
        // the card's own page offers the guide while there is no client
        Assert.Contains("href=\"/settings/google/setup\"", await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Anna.Token))).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task With_a_client_the_guide_only_says_it_is_set_up()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de");
        await w.Svc<OutsideStore>().SetClientAsync(GoogleProvider.Name, Id, "GOCSPX-test-only-0001");
        var html = await (await w.Http.SendAsync(w.Kit.Get("/settings/google/setup", w.Anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("Google ist eingerichtet", html);
        Assert.DoesNotContain("1. Projekt anlegen", html);
        Assert.DoesNotContain("from=guide", html);
        Assert.DoesNotContain("href=\"/settings/google/setup\"", await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Anna.Token))).Content.ReadAsStringAsync());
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
        var req = new HttpRequestMessage(HttpMethod.Post, "/settings/google/client" + query) { Content = body };
        req.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), false) + "=" + w.Anna.Token);
        req.Headers.Add("Origin", "http://localhost");
        return await w.Http.SendAsync(req);
    }

    private static string Location(HttpResponseMessage r) => r.Headers.Location?.ToString() ?? "";

    [Fact]
    public async Task An_upload_from_the_guide_leads_on_in_the_setup_or_back_to_the_guide()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        var bad = await UploadAsync(w, "?from=guide&setup=google", "not json");
        Assert.Equal(HttpStatusCode.SeeOther, bad.StatusCode);
        Assert.Equal("/settings/google/setup?google_error=google.file_json&setup=google", Location(bad));
        var badNoKey = await UploadAsync(w, "?from=guide", "not json");
        Assert.Equal("/settings/google/setup?google_error=google.file_json", Location(badNoKey));
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));

        var ok = await UploadAsync(w, "?from=guide&setup=google", Good);
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("/setup/steps?after=google", Location(ok));
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_clients"));
    }

    [Fact]
    public async Task An_upload_from_the_guide_without_a_key_and_one_without_from_keep_the_cards_way()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        var plainBad = await UploadAsync(w, "", "not json");
        Assert.Equal("/settings/google?google_error=google.file_json#g-admin", Location(plainBad));
        var noKeyOk = await UploadAsync(w, "?from=guide", Good);
        Assert.StartsWith("/settings/google", Location(noKeyOk));
        Assert.DoesNotContain("/setup", Location(noKeyOk));
        var plainOk = await UploadAsync(w, "?setup=google", Good);          // a key without from=guide changes nothing
        Assert.StartsWith("/settings/google", Location(plainOk));
        Assert.DoesNotContain("/setup", Location(plainOk));
    }
}
