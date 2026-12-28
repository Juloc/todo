using System.Net;
using System.Text.RegularExpressions;

namespace Todo.Tests;

/// <summary>What is done (the filter "Status", <c>?show=done</c>), against PostgreSQL: only what the person may see, under the same head, filters and tabs, taking back from there, 50 rows at a time.</summary>
public partial class DoneTests
{
    [GeneratedRegex("href=\"(/\\?[^\"]*after=[^\"]*)\"")]
    private static partial Regex Next();

    private static async Task<string> PageAsync(AppKit kit, string token, string path)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    /// <summary>A task done <paramref name="ago"/> days ago by <paramref name="by"/>; answers the completion's id.</summary>
    private static async Task<Guid> DoneAsync(AppKit kit, string title, Guid by, int ago, Guid? owner = null, Guid? area = null, int priority = 2)
    {
        var item = Guid.CreateVersion7();
        var completion = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, area_id, state, priority) values ($1, $2, $3, $4, 'done', $5)", item, owner, title, area, priority);
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date - $4::int, now() - $4::int * interval '1 day', 'tap')", completion, item, by, ago);
        return completion;
    }

    [Fact]
    public async Task Another_persons_private_things_are_not_shown_as_done_anywhere()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Hidden area', 'home')", area, anna);
        await DoneAsync(kit, "secret old", anna, 40, owner: anna, area: area);
        await DoneAsync(kit, "secret today", anna, 0, owner: anna);

        foreach (var path in new[] { "/?show=done", "/?show=done&person=" + anna, "/?show=done&area=" + area, "/?show=done&q=secret", "/areas?show=done", "/areas?t=none&show=done",
            "/areas?t=" + area + "&show=done", "/persons?show=done", "/persons?t=" + anna + "&show=done", "/persons?t=none&show=done" })
        {
            var html = await PageAsync(kit, ben, path);
            Assert.DoesNotContain("secret old", html);
            Assert.DoesNotContain("secret today", html);
            Assert.DoesNotContain("Hidden area", html);
        }
        Assert.Contains("secret old", await PageAsync(kit, token, "/?show=done"));
    }

    [Fact]
    public async Task A_list_shows_only_what_is_open_and_status_switches_in_place_with_the_filters_and_tabs()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, _) = await kit.AddPersonAsync("ben", "member");
        var (garden, car) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, null, 'Garden', 'home'), ($2, null, 'Car', 'car')", garden, car);
        await DoneAsync(kit, "mowed", ben, 0, area: garden);
        await DoneAsync(kit, "swept", anna, 3, priority: 1);
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, null, 'still open', current_date)", Guid.CreateVersion7());

        foreach (var path in new[] { "/", "/areas", "/areas?t=" + garden, "/persons?t=" + ben })
        {
            var open = await PageAsync(kit, token, path);
            Assert.DoesNotContain("mowed", open);
            Assert.DoesNotContain("swept", open);
            Assert.DoesNotContain("fits=1", open);
            Assert.Contains("name=\"show\"", open);
        }
        var done = await PageAsync(kit, token, "/?show=done");
        Assert.Contains("mowed", done);
        Assert.Contains("swept", done);
        Assert.DoesNotContain("still open", done);

        Assert.DoesNotContain("swept", await PageAsync(kit, token, "/?show=done&q=mow"));
        Assert.DoesNotContain("mowed", await PageAsync(kit, token, "/?show=done&important=1"));
        Assert.DoesNotContain("swept", await PageAsync(kit, token, "/?show=done&area=" + garden));
        Assert.DoesNotContain("swept", await PageAsync(kit, token, "/?show=done&person=" + ben));
        var tab = await PageAsync(kit, token, $"/areas?t={garden}&show=done");
        Assert.Contains("mowed", tab);
        Assert.DoesNotContain("swept", tab);
        Assert.Contains($"href=\"/areas?t={car}&show=done\"", tab);
        Assert.DoesNotContain("mowed", await PageAsync(kit, token, $"/areas?t={car}&show=done"));
        var none = await PageAsync(kit, token, "/areas?t=none&show=done");
        Assert.Contains("swept", none);
        Assert.DoesNotContain("mowed", none);
        var his = await PageAsync(kit, token, $"/persons?t={ben}&show=done");
        Assert.Contains("mowed", his);
        Assert.DoesNotContain("swept", his);

        // the old address leads to the filter, with what it asked
        var old = await kit.Client.SendAsync(kit.Get($"/done?q=mow&area={garden}&from=%2Fareas", token));
        Assert.Equal(HttpStatusCode.SeeOther, old.StatusCode);
        Assert.Equal($"/?show=done&q=mow&area={garden}", old.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Fifty_at_a_time_newest_first_and_a_row_is_taken_back_from_there()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        List<Guid> made = [];
        for (var i = 0; i < 60; i++) made.Add(await DoneAsync(kit, $"task {i:00}", anna, i, owner: anna));
        await DoneAsync(kit, "long ago", anna, 400, owner: anna);

        var first = await PageAsync(kit, token, "/?show=done");
        Assert.Contains("task 00", first);
        Assert.Contains("task 49", first);
        Assert.DoesNotContain("task 50", first);
        var second = await PageAsync(kit, token, Next().Match(first).Groups[1].Value);
        Assert.Contains("task 50", second);
        Assert.Contains("long ago", second);
        Assert.DoesNotContain("task 49", second);
        Assert.Contains((DateTime.UtcNow.AddDays(-400).Year).ToString(System.Globalization.CultureInfo.InvariantCulture) + "</h2>", second);
        Assert.Empty(Next().Match(second).Value);

        Assert.Contains($"data-swap=\"d-{made[0]:N}\"", first);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/completions/{made[0]}/remove?next=%2F%3Fshow%3Ddone", ben)).StatusCode);
        var taken = await kit.PostAsync($"/completions/{made[0]}/remove", token, ("next", "/?show=done"));
        Assert.Equal(HttpStatusCode.SeeOther, taken.StatusCode);
        Assert.StartsWith("/?show=done", taken.Headers.Location!.OriginalString);
        Assert.DoesNotContain("task 00", await PageAsync(kit, token, "/?show=done"));
        Assert.Equal("open", await kit.SqlAsync("select state from item where title = 'task 00'"));
    }
}
