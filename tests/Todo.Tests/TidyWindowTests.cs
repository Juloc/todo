using System.Net;
using System.Text.RegularExpressions;
using static Todo.Tests.TidyPages;

namespace Todo.Tests;

/// <summary>The window of "Aufräumen": both ways and what its posts do.</summary>
public class TidyWindowTests
{
    [Fact]
    public async Task The_window_shows_the_blocks_of_the_lists_overdue_tasks_and_nobody_elses_private_ones()
    {
        await using var t = await TidyKit.StartAsync();
        for (var i = 0; i < 3; i++) await t.TaskAsync(t.Anna.Id, i + 1, "week" + i);
        await t.TaskAsync(null, 20, "month0");
        await t.ChoreAsync(t.Anna.Id, 30, title: "water");
        await t.TaskAsync(t.Ben.Id, 2, "bensecret");

        var html = await PageAsync(t, "/tidy?from=%2F", t.Anna.Token);
        Assert.DoesNotContain("bensecret", html);
        Assert.Contains("data-tidy-block=\"week\"", html);
        Assert.Contains("data-tidy-block=\"month\"", html);
        Assert.Contains("data-tidy-block=\"repeat\"", html);
        Assert.DoesNotContain("data-tidy-block=\"older\"", html);
        Assert.Equal(3, Regex.Matches(html, "name=\"t-week\"").Count);
        Assert.Single(Regex.Matches(html, "name=\"t-repeat\""));
        Assert.DoesNotContain("name=\"c-repeat\" value=\"noday\"", html);
        Assert.Contains("name=\"c-week\" value=\"noday\"", html);
        Assert.Contains("Ändern", html);
    }

    [Fact]
    public async Task A_post_carries_ids_and_choices_and_the_server_decides_again()
    {
        await using var t = await TidyKit.StartAsync();
        var a = await t.TaskAsync(t.Anna.Id, 2, "a");
        var b = await t.TaskAsync(t.Anna.Id, 2, "b");
        var c = await t.TaskAsync(t.Anna.Id, 40, "c");
        var chore = await t.ChoreAsync(t.Anna.Id, 30);
        var secret = await t.TaskAsync(t.Ben.Id, 2, "secret");
        var run = Guid.CreateVersion7();
        (string, string)[] post = [("c-week", "today"), ("t-week", a.ToString()), ("t-week", b.ToString()), ("t-week", secret.ToString()), ("t-week", "junk"),
            ("c-quarter", "burn"), ("t-quarter", c.ToString()), ("c-repeat", "noday"), ("t-repeat", "r" + chore)];

        var html = await PostAsync(t, Window("age", run, 1), t.Anna.Token, post);
        Assert.Contains("2 geändert", html);
        Assert.Contains("2 waren schon geändert", html);                     // the foreign one and the repeating one
        Assert.Contains("&act=2", html);
        Assert.True(await t.DayIsAsync(a, "due_on", t.Today));
        Assert.Equal(1, await t.ColumnAsync(c, "version"));
        Assert.Equal(1, await t.ColumnAsync(secret, "version"));
        Assert.Equal(1, await t.ColumnAsync(chore, "version"));

        await PostAsync(t, Window("age", run, 1), t.Anna.Token, post);      // the same post twice
        Assert.Equal(2, await t.ColumnAsync(a, "version"));
        Assert.Equal(2L, await t.Kit.SqlAsync("select count(*) from tidy_step"));

        // "Rückgängig" in the window takes back that act
        var undone = await PostAsync(t, Window("age", run, 2) + "&undo=1", t.Anna.Token);
        Assert.Contains("2 zurückgenommen", undone);
        Assert.True(await t.DayIsAsync(a, "due_on", t.Today.AddDays(-2)));
    }

    [Fact]
    public async Task The_way_last_used_is_kept()
    {
        await using var t = await TidyKit.StartAsync();
        var a = await t.TaskAsync(t.Anna.Id, 2);
        await t.TaskAsync(t.Anna.Id, 3);
        Assert.Contains("data-tidy-block", await PageAsync(t, "/tidy?from=%2F", t.Anna.Token));
        await PostAsync(t, Window("one", Guid.CreateVersion7(), 1), t.Anna.Token, ("id", a.ToString()), ("do", "skip"), ("n", "2"), ("skip", ""), ("trail", ""));
        var again = await PageAsync(t, "/tidy?from=%2F", t.Anna.Token);
        Assert.DoesNotContain("data-tidy-block", again);
        Assert.Contains("1 von 2", again);
        Assert.Equal(0L, await t.Kit.SqlAsync("select count(*) from user_settings where user_id = $1 and key = 'tidy_way'", t.Ben.Id));
        Assert.Equal("\"one\"", (string)(await t.Kit.SqlAsync("select value::text from user_settings where user_id = $1 and key = 'tidy_way'", t.Anna.Id))!);
    }

    [Fact]
    public async Task One_by_one_skips_acts_and_goes_back_as_often_as_wanted()
    {
        await using var t = await TidyKit.StartAsync();
        var oldest = await t.TaskAsync(t.Anna.Id, 30, "oldest");
        var middle = await t.TaskAsync(t.Anna.Id, 20, "middle");
        var newest = await t.ChoreAsync(t.Anna.Id, 10, n: 3, title: "newest");
        var run = Guid.CreateVersion7();
        var url = "/tidy?from=%2F&way=one&run=" + run.ToString("D");
        var html = await PageAsync(t, url + "&act=1", t.Anna.Token);
        Assert.Contains("oldest", html);
        Assert.Contains("1 von 3", html);

        async Task<string> PressAsync(string what, int act) => html = await PostAsync(t, url + "&act=" + act, t.Anna.Token,
            ("id", Hidden(html, "id")), ("do", what), ("n", Hidden(html, "n")), ("skip", Hidden(html, "skip")), ("trail", Hidden(html, "trail")), ("start", Hidden(html, "start")));

        await PressAsync("skip", 1);
        Assert.Contains("2 von 3", html);
        Assert.Equal(middle.ToString("D"), Hidden(html, "id"));
        await PressAsync("today", 1);
        Assert.Equal(newest.ToString("D"), Hidden(html, "id"));
        Assert.Contains("3 von 3", html);
        Assert.DoesNotContain("value=\"noday\"", html);                      // a repeating one keeps a day
        await PressAsync("done", 2);
        Assert.Equal(oldest.ToString("D"), Hidden(html, "id"));              // a new round: only the passed-over one is left
        await PressAsync("back", 3);
        Assert.Equal(newest.ToString("D"), Hidden(html, "id"));
        Assert.Equal(0L, await t.Kit.SqlAsync("select count(*) from completion"));
        await PressAsync("back", 3);
        Assert.Equal(middle.ToString("D"), Hidden(html, "id"));
        Assert.True(await t.DayIsAsync(middle, "due_on", t.Today.AddDays(-20)));
        Assert.Contains("disabled", html);
    }

    [Fact]
    public async Task With_nothing_left_the_window_says_so_and_offers_to_take_back()
    {
        await using var t = await TidyKit.StartAsync();
        var a = await t.TaskAsync(t.Anna.Id, 2);
        var html = await PostAsync(t, Window("age", Guid.CreateVersion7(), 1), t.Anna.Token, ("c-week", "done"), ("t-week", a.ToString()));
        Assert.Contains("Alles aufgeräumt", html);
        Assert.Contains("&undo=1", html);
        Assert.Contains("Fertig", html);
    }
}
