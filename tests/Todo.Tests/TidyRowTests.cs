using System.Net;
using System.Text.RegularExpressions;
using static Todo.Tests.TidyPages;

namespace Todo.Tests;

/// <summary>The row of "Aufräumen" in the list, in its states.</summary>
public class TidyRowTests
{
    [Fact]
    public async Task The_row_comes_from_five_overdue_tasks_on_and_only_with_the_right_to_write()
    {
        await using var t = await TidyKit.StartAsync(o => o with { Roles = [.. o.Roles, new("viewer", new Base.Core.Localized("Viewer", "Ansicht"), ["items.read"])] });
        for (var i = 0; i < 4; i++) await t.TaskAsync(null, i + 1);
        Assert.False(HasKey(await PageAsync(t, "/", t.Anna.Token)));
        await t.TaskAsync(null, 9);
        foreach (var list in new[] { "/", "/items", "/?by=area", "/?by=person" }) Assert.True(HasKey(await PageAsync(t, list, t.Anna.Token)), list);
        foreach (var list in new[] { "/inbox", "/upcoming" }) Assert.False(HasKey(await PageAsync(t, list, t.Anna.Token)), list);
        var viewer = await t.Kit.AddPersonAsync("vera", "viewer");
        Assert.False(HasKey(await PageAsync(t, "/", viewer.Token)));
        Assert.Equal(HttpStatusCode.Forbidden, (await t.Kit.Client.SendAsync(t.Kit.Get("/tidy?from=%2F", viewer.Token), TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task The_row_after_a_run_says_what_was_tidied_and_takes_the_whole_run_back()
    {
        await using var t = await TidyKit.StartAsync();
        var items = new List<Guid>();
        for (var i = 0; i < 6; i++) items.Add(await t.TaskAsync(t.Anna.Id, i + 1, "n" + i));
        var run = Guid.CreateVersion7();
        await PostAsync(t, Window("age", run, 1), t.Anna.Token, [("c-week", "today"), .. items.Select(i => ("t-week", i.ToString()))]);

        var list = await PageAsync(t, "/", t.Anna.Token);
        Assert.Contains("6 aufgeräumt", list);
        Assert.Contains($"/tidy/undo?run={run:D}", list);
        Assert.False(HasKey(list));                                            // nothing is late any more: no small key, the column stays for the row
        Assert.Contains("Überfällig", list);
        Assert.DoesNotContain("bei Google", list);
        Assert.Contains("6 aufgeräumt", await PageAsync(t, "/?by=area", t.Anna.Token));
        Assert.DoesNotContain("aufgeräumt", await PageAsync(t, "/", t.Ben.Token));
        Assert.Contains("6 aufgeräumt", await PageAsync(t, "/tidy/state", t.Anna.Token));

        await t.TaskAsync(t.Anna.Id, 3, "new");
        Assert.True(HasKey(await PageAsync(t, "/", t.Anna.Token)));       // the small key

        await t.Kit.SqlAsync("update item set version = version + 1 where id = $1", items[0]);
        var response = await t.Kit.PostAsync($"/tidy/undo?run={run:D}", t.Anna.Token, ("next", "/"));
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.True(await t.DayIsAsync(items[1], "due_on", t.Today.AddDays(-2)));
        Assert.True(await t.DayIsAsync(items[0], "due_on", t.Today));
        Assert.Equal(HttpStatusCode.NotFound, (await t.Kit.PostAsync($"/tidy/undo?run={run:D}", t.Ben.Token, ("next", "/"))).StatusCode);
    }

    [Fact]
    public async Task The_row_says_how_far_google_is_and_what_it_refused()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-anna", "Groceries")).Ok);
        var area = await w.LinkAsync(w.Anna, "Groceries");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5).ToString("yyyy-MM-dd");
        var items = new List<Guid>();
        for (var i = 0; i < 3; i++) items.Add(await w.ItemAsync(w.Anna.Id, area, "g" + i, day));
        await w.RunSyncAsync(w.Anna.Id);
        var response = await w.Kit.PostAsync($"/tidy?from=%2F&way=age&run={Guid.CreateVersion7():D}&act=1", w.Anna.Token, [("c-week", "today"), .. items.Select(i => ("t-week", i.ToString()))]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        async Task<string> RowAsync()
        {
            var request = w.Kit.Get("/", w.Anna.Token);
            request.Headers.Add("Accept-Language", "de");
            return WebUtility.HtmlDecode(await (await w.Kit.Client.SendAsync(request, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        var waiting = await RowAsync();
        Assert.Contains("0 von 3 bei Google", waiting);
        Assert.Contains("data-stream=\"/api/live/tidy\"", waiting);
        await w.Kit.SqlAsync("update google_outbox set failed = true where item_id = $1", items[0]);
        await w.Kit.SqlAsync("delete from google_outbox where not failed");
        var refused = await RowAsync();
        Assert.Contains("1 bei Google abgelehnt", refused);
        Assert.DoesNotContain("data-stream=\"/api/live/tidy\"", refused);
    }
}
