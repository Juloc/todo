using System.Net;
using System.Text.RegularExpressions;

namespace Todo.Tests;

/// <summary>"Erledigt" (<c>/done</c>) and the way to it, against PostgreSQL: only what the person may see, taking back from there, 50 rows at a time.</summary>
public partial class DoneTests
{
    [GeneratedRegex("href=\"(/done\\?[^\"]*after=[^\"]*)\"")]
    private static partial Regex Next();

    private static async Task<string> PageAsync(AppKit kit, string token, string path)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    /// <summary>A task done <paramref name="ago"/> days ago by <paramref name="by"/>; answers the completion's id.</summary>
    private static async Task<Guid> DoneAsync(AppKit kit, string title, Guid by, int ago, Guid? owner = null, Guid? area = null)
    {
        var item = Guid.CreateVersion7();
        var completion = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, area_id, state) values ($1, $2, $3, $4, 'done')", item, owner, title, area);
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date - $4::int, now() - $4::int * interval '1 day', 'tap')", completion, item, by, ago);
        return completion;
    }

    [Fact]
    public async Task Another_persons_private_things_are_not_on_the_page_and_offer_no_way_there()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Hidden area', 'home')", area, anna);
        await DoneAsync(kit, "secret old", anna, 40, owner: anna, area: area);
        await DoneAsync(kit, "secret today", anna, 0, owner: anna);

        foreach (var path in new[] { "/done", "/done?person=" + anna, "/done?area=" + area, "/done?q=secret" })
        {
            var html = await PageAsync(kit, ben, path);
            Assert.DoesNotContain("secret old", html);
            Assert.DoesNotContain("secret today", html);
            Assert.DoesNotContain("Hidden area", html);
        }
        Assert.DoesNotContain("tdb-past", await PageAsync(kit, ben, "/"));
        Assert.Contains("secret old", await PageAsync(kit, token, "/done"));
    }

    [Fact]
    public async Task The_way_there_stands_only_where_something_was_done_and_carries_the_tabs_choice()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, _) = await kit.AddPersonAsync("ben", "member");
        var (garden, car) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, null, 'Garden', 'home'), ($2, null, 'Car', 'car')", garden, car);
        Assert.DoesNotContain("tdb-past", await PageAsync(kit, token, "/"));

        await DoneAsync(kit, "mowed", ben, 3, area: garden);
        foreach (var path in new[] { "/", "/?q=nothing", "/areas", "/areas?t=" + garden, "/persons?t=" + ben })
            Assert.Contains("tdb-past", await PageAsync(kit, token, path));
        Assert.DoesNotContain("tdb-past", await PageAsync(kit, token, "/areas?t=" + car));
        Assert.DoesNotContain("tdb-past", await PageAsync(kit, token, "/persons?t=" + anna));
        Assert.Contains($"/done?area={garden}&from=%2Fareas%3Ft%3D{garden}", await PageAsync(kit, token, "/areas?t=" + garden));
        Assert.Contains($"/done?person={ben}&from=%2Fpersons%3Ft%3D{ben}", await PageAsync(kit, token, "/persons?t=" + ben));
        Assert.DoesNotContain("mowed", await PageAsync(kit, token, "/done?area=" + car));
        Assert.DoesNotContain("mowed", await PageAsync(kit, token, "/done?person=" + anna));
        Assert.Contains("mowed", await PageAsync(kit, token, $"/done?person={ben}&area={garden}"));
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

        var first = await PageAsync(kit, token, "/done?from=%2Fareas");
        Assert.Contains("task 00", first);
        Assert.Contains("task 49", first);
        Assert.DoesNotContain("task 50", first);
        Assert.Contains("href=\"/areas\"", first);
        var second = await PageAsync(kit, token, Next().Match(first).Groups[1].Value);
        Assert.Contains("task 50", second);
        Assert.Contains("long ago", second);
        Assert.DoesNotContain("task 49", second);
        Assert.Contains((DateTime.UtcNow.AddDays(-400).Year).ToString(System.Globalization.CultureInfo.InvariantCulture) + "</h2>", second);
        Assert.Empty(Next().Match(second).Value);

        Assert.Contains($"data-swap=\"d-{made[0]:N}\"", first);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/completions/{made[0]}/remove?next=%2Fdone", ben)).StatusCode);
        var taken = await kit.PostAsync($"/completions/{made[0]}/remove", token, ("next", "/done?from=%2Fareas"));
        Assert.Equal(HttpStatusCode.SeeOther, taken.StatusCode);
        Assert.StartsWith("/done?from=%2Fareas", taken.Headers.Location!.OriginalString);
        Assert.DoesNotContain("task 00", await PageAsync(kit, token, "/done"));
        Assert.Equal("open", await kit.SqlAsync("select state from item where title = 'task 00'"));
    }
}
