using System.Net;
using System.Text;
using Base.Accounts;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Todo.Google;

namespace Todo.Tests;

/// <summary>
/// What protects on the Google pages (docs/GOOGLE-SYNC.md, section 8): the upload of Google's client file (administrators only, the base's form rules, a strict reader), the secret that is never in any answer, and
/// the one public page (<c>/privacy</c>) beside pages that all need a session. How the pages look is checked by looking at them, not by tests.
/// </summary>
public class GooglePagesTests
{
    private const string Secret = "GOCSPX-never-in-any-answer-4711";
    private const string Id = "standin-1234567890abcdef.apps.googleusercontent.com";

    private static string Good(string redirect = "http://localhost/outside/google/callback") =>
        $$$"""{"web":{"client_id":"{{{Id}}}","project_id":"p","client_secret":"{{{Secret}}}","redirect_uris":["{{{redirect}}}"],"auth_uri":"https://accounts.example.com/o"}}""";

    /// <summary>A multipart post as the page's file drop sends it: the session's token first, then the file.</summary>
    private static async Task<HttpResponseMessage> UploadAsync(GoogleWorld w, (Guid Id, string Token) who, string fileName, string content, bool token = true, bool origin = true, bool confirm = true)
    {
        var caller = await w.CallerOfAsync(who.Token);
        var body = new MultipartFormDataContent();
        if (token) body.Add(new StringContent(caller.FormToken), "_token");
        if (confirm) body.Add(new StringContent("outside.client"), Base.Service.StepUpRule.ButtonField);     // the drop form writes it: its send button is the confirmation
        body.Add(new StringContent(content, Encoding.UTF8, "application/json"), "file", fileName);
        var req = new HttpRequestMessage(HttpMethod.Post, OutsidePaths.ClientUpload("google")) { Content = body };
        req.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), false) + "=" + who.Token);
        if (origin) req.Headers.Add("Origin", "http://localhost");
        return await w.Http.SendAsync(req);
    }

    /// <summary>The two values typed by hand, as the page's form posts them after "Really?" (the same text fields and the press's confirm field: a critical step runs only through a page's post, AUTH-15).</summary>
    private static async Task<HttpResponseMessage> PostClientAsync(GoogleWorld w, (Guid Id, string Token) who, string clientId, string secret)
    {
        var caller = await w.CallerOfAsync(who.Token);
        var req = new HttpRequestMessage(HttpMethod.Post, "/settings/google")
        {
            Content = new FormUrlEncodedContent([new("_token", caller.FormToken), new(Base.Service.StepUpRule.ButtonField, "outside.client"), new("do", "client"), new("client_id", clientId), new("client_secret", secret)])
        };
        req.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), false) + "=" + who.Token);
        req.Headers.Add("Origin", "http://localhost");
        return await w.Http.SendAsync(req);
    }

    private static string Location(HttpResponseMessage r) => r.Headers.Location?.ToString() ?? "";

    private static async Task<string> PageAsync(GoogleWorld w, (Guid Id, string Token) who, string path = "/settings/google")
    {
        var res = await w.Http.SendAsync(w.Kit.Get(path, who.Token));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Only_an_administrator_uploads_the_client_file_and_through_the_forms_rules()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(w, w.Ben, "client.json", Good())).StatusCode);                    // a member
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(w, w.Anna, "client.json", Good(), token: false)).StatusCode);    // no form token
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(w, w.Anna, "client.json", Good(), origin: false)).StatusCode);   // not from the own page
        var anon = await w.Http.PostAsync(OutsidePaths.ClientUpload("google"), new MultipartFormDataContent { { new StringContent(Good()), "file", "client.json" } });
        Assert.True(anon.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Redirect, anon.StatusCode.ToString());
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));

        var ok = await UploadAsync(w, w.Anna, "client.json", Good());
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.DoesNotContain("outside_error", Location(ok));
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_clients"));
        Assert.Equal(Id, (await w.Svc<Base.Accounts.OutsideStore>().GetClientAsync("google"))!.ClientId);
        Assert.Equal(Secret, (await w.Svc<Base.Accounts.OutsideStore>().GetClientAsync("google"))!.ClientSecret);
    }

    [Theory]
    [InlineData("client.txt", "{\"web\":{}}", "outside.file_type")]                                                     // wrong type
    [InlineData("client.json", "this is not json", "outside.file_json")]
    [InlineData("client.json", "{\"web\":{\"client_id\":\"a\",}}", "outside.file_json")]                                // a trailing comma
    [InlineData("client.json", "[1,2]", "outside.file_json")]
    [InlineData("client.json", "{\"installed\":{\"client_id\":\"a\",\"client_secret\":\"b\"}}", "outside.file_fields")]    // a desktop client: not a web client
    [InlineData("client.json", "{\"web\":{\"client_id\":\"a\"}}", "outside.file_fields")]                                // no secret
    [InlineData("client.json", "{\"web\":{\"client_id\":\"\",\"client_secret\":\"b\"}}", "outside.file_fields")]
    [InlineData("client.json", "{\"web\":{\"client_id\":\"a\",\"client_secret\":\"b\",\"redirect_uris\":\"x\"}}", "outside.file_fields")]
    [InlineData("client.json", "{\"web\":{\"client_id\":\"a b\",\"client_secret\":\"b\"}}", "outside.file_fields")]
    public async Task A_wrong_file_is_refused_and_nothing_is_stored(string name, string content, string code)
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var res = await UploadAsync(w, w.Anna, name, content);
        Assert.Equal(HttpStatusCode.SeeOther, res.StatusCode);
        Assert.Contains("outside_error=" + code, Location(res));
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));
        // the card says it in words, and never echoes what was uploaded
        var shown = await PageAsync(w, w.Anna, OutsidePaths.Guide("google") + "?outside_error=" + code);
        Assert.Contains("notice danger", shown);
        Assert.DoesNotContain(content, shown);
    }

    [Fact]
    public async Task An_upload_nobody_confirmed_asks_Really_and_stores_nothing()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var res = await UploadAsync(w, w.Anna, "client.json", Good(), confirm: false);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);                                                   // the question on the same page (AUTH-15), not a redirect
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));
        // the guide's drop form carries the confirmation, so a real upload is not asked twice
        Assert.Contains("name=\"" + Base.Service.StepUpRule.ButtonField + "\"", await PageAsync(w, w.Anna, OutsidePaths.Guide("google")));
    }

    [Fact]
    public async Task A_file_over_the_cap_is_refused_whatever_it_holds()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var padding = new string(' ', OutsideClientFile.MaxBytes);
        var res = await UploadAsync(w, w.Anna, "client.json", Good() + padding);                      // valid JSON, one byte class too many
        Assert.Contains("outside.file_too_big", Location(res));
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));
        // and the base's service does not trust the page
        var direct = await w.RunAsync(w.Anna.Token, w.Svc<SaveOutsideClientFile>(), new OutsideClientFileInput("google", "client.json", Good() + padding));
        Assert.Equal("outside.file_too_big", direct.Error!.Code);
        Assert.Equal(403, (await w.RunAsync(w.Ben.Token, w.Svc<SaveOutsideClientFile>(), new OutsideClientFileInput("google", "client.json", Good()))).Error!.Status);
        Assert.Equal(403, (await w.RunAsync(w.Ben.Token, w.Svc<RemoveGoogleClient>(), new Base.Service.None())).Error!.Status);
        Assert.Equal(403, (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleClient>(), new Base.Service.None())).Error!.Status);
    }

    [Fact]
    public async Task The_secret_is_never_in_any_answer_and_the_id_is_shortened()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var res = await UploadAsync(w, w.Anna, "client.json", Good());
        Assert.DoesNotContain(Secret, Location(res));
        Assert.DoesNotContain(Secret, await res.Content.ReadAsStringAsync());
        Assert.DoesNotContain(Secret, string.Join(';', res.Headers.SelectMany(h => h.Value)));

        foreach (var who in new[] { w.Anna, w.Ben })
        {
            var page = await PageAsync(w, who);
            Assert.DoesNotContain(Secret, page);
            Assert.DoesNotContain(Id, page);                                  // not even the whole id: a member sees no set-up card at all, an administrator the shortened id
        }
        var admin = await PageAsync(w, w.Anna);
        Assert.Contains("stored, encrypted", admin);
        Assert.Contains("stan…cdef.apps.googleusercontent.com", admin);
        Assert.DoesNotContain("stored, encrypted", await PageAsync(w, w.Ben));
        // at rest: the column holds the encrypted value only
        Assert.DoesNotContain(Secret, (string)(await w.Kit.SqlAsync("select secret_sealed from outside_clients"))!);
        // the by-hand form: a refused entry shows the form again, and the secret typed is not written back
        var again = await w.Kit.PostAsync("/settings/google", w.Anna.Token, ("do", "client"), ("client_id", "has space"), ("client_secret", Secret), ("_form", "client-form"));
        Assert.DoesNotContain(Secret, await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_card_says_whether_the_return_address_matches()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        await UploadAsync(w, w.Anna, "client.json", Good());
        Assert.Contains("matches this To-Do", await PageAsync(w, w.Anna));
        await UploadAsync(w, w.Anna, "client.json", Good("https://other.example.com/google/callback"));
        var page = await PageAsync(w, w.Anna);
        Assert.Contains("does not match", page);
        Assert.Contains("https://other.example.com/google/callback", page);
    }

    [Fact]
    public async Task Removing_the_client_is_for_administrators_and_asks_first()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        await UploadAsync(w, w.Anna, "client.json", Good());
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Http.SendAsync(w.Kit.Get("/settings/google/remove", w.Ben.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Http.SendAsync(w.Kit.Get("/settings/google/remove", w.Anna.Token))).StatusCode);
        await w.Kit.PostAsync("/settings/google", w.Ben.Token, ("do", "client_remove"));          // a member's post: the service refuses, nothing is removed
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_clients"));
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.PostAsync("/settings/google", w.Anna.Token, ("do", "client_remove"))).StatusCode);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));
    }

    [Fact]
    public async Task Connecting_again_with_the_same_account_keeps_the_lists_and_links_while_connected_and_after_needs_reconnect()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        var area = await w.LinkAsync(w.Ben, "Mine");
        var item = await w.ItemAsync(w.Ben.Id, area, "Bread");
        var list = (Guid)(await w.Kit.SqlAsync("select id from google_list where user_id = $1 and title = 'Mine'", w.Ben.Id))!;
        await w.Kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) values ($1, $2, $3, 'task-1', 'h') on conflict do nothing", item, w.Ben.Id, list);
        var links = await w.CountAsync("select count(*) from google_link where user_id = $1", w.Ben.Id);
        Assert.True(links >= 1);

        // connected: the card offers "Connect again" as a form to the base's connect door, next to sync and disconnect
        var page = await (await w.Http.SendAsync(w.Kit.Get("/settings/google", w.Ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains("action=\"" + OutsidePaths.Connect(GoogleProvider.Name) + "\"", page);
        Assert.Contains("Connect again", page);

        // the same account while connected: nothing of Todo's goes
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben")).Ok);
        Assert.Equal("connected", (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
        Assert.Equal(links, await w.CountAsync("select count(*) from google_link where user_id = $1", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_list where user_id = $1 and area_id is not null", w.Ben.Id));

        // the grant ran out (needs_reconnect), then the same account again: still nothing goes
        await w.Kit.SqlAsync("update outside_accounts set state = 'needs_reconnect' where user_id = $1", w.Ben.Id);
        Assert.Equal("needs_reconnect", (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben")).Ok);
        Assert.Equal("connected", (await w.RunAsync(w.Ben.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Status);
        Assert.Equal(links, await w.CountAsync("select count(*) from google_link where user_id = $1", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_list where user_id = $1 and area_id is not null", w.Ben.Id));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", item));
    }

    [Fact]
    public async Task The_disconnect_and_remove_questions_name_Google_Tasks_in_their_title()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        await UploadAsync(w, w.Anna, "client.json", Good());
        foreach (var path in new[] { "/settings/google/disconnect", "/settings/google/remove" })
        {
            var html = await (await w.Http.SendAsync(w.Kit.Get(path, w.Anna.Token))).Content.ReadAsStringAsync();
            Assert.DoesNotContain("{name}", html);
            Assert.Contains("Google Tasks", html);
        }
    }

    [Theory]
    [InlineData(false, "To-Do takes its access back at Google")]
    [InlineData(true, "Only To-Do forgets your Google account")]
    public async Task The_disconnect_question_says_what_happens_with_the_client_the_connection_is_on(bool hubClient, string words)
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        await w.Kit.SqlAsync("update outside_accounts set hub_client = $1 where user_id = $2", hubClient, w.Ben.Id);      // the base marks a connection made with the hub's client (decision 892)
        var html = await (await w.Http.SendAsync(w.Kit.Get("/settings/google/disconnect", w.Ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains(words, html);
        Assert.Equal(hubClient, !html.Contains("takes its access back"));
    }

    [Fact]
    public async Task Privacy_is_public_and_every_other_page_of_the_google_part_needs_a_session()
    {
        await using var w = await GoogleWorld.StartAsync(standIn: false);
        w.Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var open = await w.Http.GetAsync("/privacy");
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        var html = await open.Content.ReadAsStringAsync();
        Assert.Contains("Privacy", html);
        Assert.DoesNotContain("/settings/google", html);                       // no menu of the app for someone who is not signed in
        foreach (var path in new[] { "/settings/google", "/settings/google/disconnect", "/settings/google/remove", "/" })
        {
            var res = await w.Http.GetAsync(path);
            Assert.NotEqual(HttpStatusCode.OK, res.StatusCode);
            Assert.True(res.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther or HttpStatusCode.Unauthorized, path + " " + res.StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await w.Http.SendAsync(w.Kit.Get("/privacy", w.Ben.Token))).StatusCode);       // signed in: the same page inside the app
    }

    [Theory]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b"}}""", true)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["https://x.example.com/cb"]}}""", true)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b"}} trailing""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b"} /* comment */}""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":[1]}}""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["http://evil.example.com/cb"]}}""", false)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["http://localhost:8080/google/callback"]}}""", true)]
    [InlineData("""{"web":{"client_id":"a","client_secret":"b","redirect_uris":["ftp://x.example.com/cb"]}}""", false)]
    [InlineData("""{"a":{"a":{"a":{"a":{"a":{"a":{"a":{"a":{"a":{"web":{}}}}}}}}}}}""", false)]                // deeper than the file is
    public void The_reader_takes_only_what_it_needs(string json, bool ok) =>
        Assert.Equal(ok, OutsideClientFile.Parse(Encoding.UTF8.GetBytes(json)).Content is not null);

    [Fact]
    public void The_reader_refuses_a_file_over_the_cap_and_an_empty_one()
    {
        Assert.Equal("outside.file_too_big", OutsideClientFile.Parse(new byte[OutsideClientFile.MaxBytes + 1]).Error);
        Assert.Equal("outside.file_missing", OutsideClientFile.Parse([]).Error);
    }

    [Fact]
    public async Task Removing_the_client_revokes_every_grant_and_disconnects_everybody()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-a", "L1")).Ok);
        var refresh = w.OAuth.Refresh.Keys.Single();
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<RemoveGoogleClient>(), new Base.Service.None())).Ok);
        Assert.Contains(refresh, w.OAuth.Revoked);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_clients"));
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list"));
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_revoke_queue"));
    }

    [Fact]
    public async Task A_different_client_id_revokes_the_old_grants_and_the_same_one_does_not()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-a", "L1")).Ok);
        var refresh = w.OAuth.Refresh.Keys.Single();
        // the same id with a new secret: nobody is disconnected
        Assert.Equal(HttpStatusCode.SeeOther, (await PostClientAsync(w, w.Anna, "standin-client", "standin-secret")).StatusCode);
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.DoesNotContain(refresh, w.OAuth.Revoked);
        // another id: the old grant is revoked and the connection is gone
        Assert.Equal(HttpStatusCode.SeeOther, (await PostClientAsync(w, w.Anna, "standin-other", "standin-secret")).StatusCode);
        Assert.Contains(refresh, w.OAuth.Revoked);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_clients where client_id = 'standin-other'"));
    }
}
