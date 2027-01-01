using System.Net;
using Base.Web;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Todo.Google;
using Todo.Services;

namespace Todo.Tests;

/// <summary>Every press of a button built for rhythm, suggestions and Google's repeats is followed to the page it lands on, with script and without: never "not found", never empty.</summary>
public class PressTests
{
    private static async Task<string> LandAsync(AppKit kit, string token, HttpResponseMessage response)
    {
        while (response.StatusCode is HttpStatusCode.SeeOther or HttpStatusCode.Found)
        {
            var get = kit.Get(response.Headers.Location!.ToString(), token);
            get.Headers.Add("Accept-Language", "de");
            response = await kit.Client.SendAsync(get, TestContext.Current.CancellationToken);
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain("Seite nicht gefunden", html);
        Assert.Contains("<main", html);
        return html;
    }

    private static async Task<string> PressAsync(AppKit kit, string token, string url, bool script, params (string Name, string Value)[] fields)
    {
        if (script) return await LandAsync(kit, token, await kit.PostAsync(url, token, fields));
        // without script the browser sends the form with its token and no header of the app
        var shown = await kit.Client.SendAsync(kit.Get("/", token), TestContext.Current.CancellationToken);
        var secret = System.Text.RegularExpressions.Regex.Match(await shown.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), "name=\"_token\" value=\"([^\"]+)\"").Groups[1].Value;
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Append(("_token", secret)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), https: false) + "=" + token);
        request.Headers.Add("Origin", "http://localhost");
        return await LandAsync(kit, token, await kit.Client.SendAsync(request, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Yes_no_and_undo_of_a_google_repeat_end_on_the_list_with_the_note_also_when_answered_before(bool script)
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "anna@example.com", "Home")).Ok);
        await w.LinkAsync(w.Anna, "Home");
        var list = w.ListOf("anna@example.com", "Home");
        string Day(int from) => DateTime.UtcNow.Date.AddDays(from).ToString("yyyy-MM-dd") + "T00:00:00.000Z";
        foreach (var title in new[] { "Bins", "Gym" })
        {
            w.Stand.Add(list, title, due: Day(-14), completed: true);
            w.Stand.Add(list, title, due: Day(-7), completed: true);
            w.Stand.Add(list, title, due: Day(0));
        }
        await w.RunSyncAsync(w.Anna.Id);

        var kit = w.Kit;
        var asks = (await w.RunAsync(w.Anna.Token, w.Svc<ReadTidyState>(), new Base.Service.None())).Value.Series;
        (string, string)[] Fields(SeriesAsk a, string answer) => [("next", "/items"), ("list", a.List.ToString("D")), ("key", a.Key), ("answer", answer)];

        // one question at a time on the list
        var page = await LandAsync(kit, w.Anna.Token, await kit.Client.SendAsync(kit.Get("/items", w.Anna.Token), TestContext.Current.CancellationToken));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "value=\"yes\""));

        var yes = await PressAsync(kit, w.Anna.Token, "/series", script, Fields(asks[0], "yes"));
        Assert.Contains("value=\"undo\"", yes);
        Assert.Contains("value=\"yes\"", yes);                                  // the next one
        await PressAsync(kit, w.Anna.Token, "/series", script, Fields(asks[0], "yes"));      // another window answers again
        Assert.Contains("value=\"yes\"", await PressAsync(kit, w.Anna.Token, "/series", script, Fields(asks[0], "undo")));
        await PressAsync(kit, w.Anna.Token, "/series", script, Fields(asks[0], "undo"));
        Assert.Contains("value=\"undo\"", await PressAsync(kit, w.Anna.Token, "/series", script, Fields(asks[1], "no")));
        // gone meanwhile
        await kit.SqlAsync("delete from google_series");
        foreach (var answer in new[] { "yes", "no", "undo" }) await PressAsync(kit, w.Anna.Token, "/series", script, Fields(asks[1], answer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_rhythm_saved_in_the_window_and_the_keys_of_a_card_land_on_a_page(bool script)
    {
        var ai = new FakeAi();
        await using var t = await TidyKit.StartAsync(more: b => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<Todo.Ai.IAiClient>(b.Services, ai));
        var kit = t.Kit;
        var a = await t.TaskAsync(t.Anna.Id, 5, "Bins");
        await t.TaskAsync(t.Anna.Id, 4, "Gym");
        ai.Answers.Enqueue("""{"items":[{"n":1,"do":"today","why":"alt","title":"Better"},{"n":2,"do":"today","why":"alt"}]}""");
        var window = TidyPages.Window("ai", Guid.CreateVersion7(), 1);
        var first = await PressAsync(kit, t.Anna.Token, window, script, ("do", "ask"));
        var id = a.ToString("D");
        (string, string)[] card = [("p-ai-today", id + ".today"), ("t-ai-today", id), ("c-ai-today", "today"), ("w-" + id, "today"), ("o-" + id, "1"),
            ("e-t0-" + id, "Bins"), ("e-t-" + id, "Mine"), ("e-r0-" + id, "once"), ("repeat-" + id, "own"), ("n-" + id, "2"), ("unit-" + id, "week"), ("wd-" + id, "1")];
        Assert.Contains("von dir geändert", await PressAsync(kit, t.Anna.Token, window, script, [.. card, ("reset", "orig." + id)]));
        Assert.Contains("value=\"Better\"", await PressAsync(kit, t.Anna.Token, window, script, [.. card, ("reset", "ai." + id)]));
        await PressAsync(kit, t.Anna.Token, window, script, [.. card, ("reset", "r." + id)]);
        var done = await PressAsync(kit, t.Anna.Token, window, script, card);
        Assert.Contains("1 geändert", done);

        var saved = await PressAsync(kit, t.Anna.Token, "/items/" + id + "/window?from=%2Fitems", script,
            ("version", (await t.ColumnAsync(a, "version"))!.ToString()!), ("title", "Mine"), ("kind", "task"), ("repeat", "own"), ("n", "5"), ("unit", "day"), ("who", "mine"), ("who0", "mine"), ("priority", "2"));
        Assert.Contains("Mine", saved);
        Assert.Equal("every|5|day", await kit.SqlAsync("select rule_kind || '|' || rule_n || '|' || rule_unit from item where id = $1", a));
    }
}
