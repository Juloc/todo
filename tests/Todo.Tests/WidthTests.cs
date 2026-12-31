using System.Text.RegularExpressions;
using Xunit;

namespace Todo.Tests;

/// <summary>What the board shows depends on the width of the window, never on what a device says of itself; the order of the overdue tasks is the same, only the list is turned round.</summary>
public sealed class WidthTests
{
    private const string IPhone = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";

    /// <summary>The page without what differs from call to call (ids of a post, tokens).</summary>
    private static string Steady(string page) => Regex.Replace(Regex.Replace(page, "[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[0-9a-f]{4}-[0-9a-f]{12}", "id"), "name=\"_token\" value=\"[^\"]*\"|data-token=\"[^\"]*\"", "token");

    [Fact]
    public async Task The_list_and_the_areas_hold_the_same_keys_whatever_the_device_says()
    {
        await using var kit = await AppKit.StartAsync();
        var anna = await kit.AddPersonAsync("anna", "admin");
        await kit.SqlAsync("insert into area (id, owner_id, name, icon, sort) values ($1, null, 'Kitchen', 'home', 0)", Guid.CreateVersion7());
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Old', current_date - 3)", Guid.CreateVersion7(), anna.Id);

        async Task<string> Page(string path, bool hint, string? agent)
        {
            var request = kit.Get(path, anna.Token);
            if (hint) request.Headers.Add("Sec-CH-UA-Mobile", "?1");
            if (agent is not null) request.Headers.Add("User-Agent", agent);
            return Steady(await (await kit.Client.SendAsync(request)).Content.ReadAsStringAsync());
        }

        foreach (var path in new[] { "/", "/areas" })
        {
            await Page(path, false, null);      // the first look notes the last view and reads what it has not yet
            var computer = await Page(path, false, null);
            Assert.Equal(computer, await Page(path, true, IPhone));
            Assert.Equal(computer, await Page(path, false, IPhone));
            Assert.Contains("href=\"/tidy?", computer);
        }
        // what can be done stands with the acts of the page (a computer's pill, a phone's dots), never in its head or in the board
        var areas = await Page("/areas", false, null);
        Assert.Contains("href=\"/settings/areas/new\"", areas);
        Assert.DoesNotContain("page-actions", areas);
        var board = areas[areas.IndexOf("tab-panel fill", StringComparison.Ordinal)..];
        Assert.DoesNotContain("/settings/areas/", board[..board.IndexOf("</section>", StringComparison.Ordinal)]);
        // a tab is a plain link: nothing on the page changes it by script
        Assert.DoesNotContain("<b-tabs", areas);
        Assert.DoesNotContain("TabPanel.js", areas);
    }

    [Fact]
    public async Task A_tab_starts_with_the_youngest_overdue_task_and_only_the_list_is_turned_round()
    {
        await using var kit = await AppKit.StartAsync();
        var anna = await kit.AddPersonAsync("anna", "admin");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon, sort) values ($1, null, 'Kitchen', 'home', 0)", area);
        const string insert = "insert into item (id, owner_id, title, area_id, due_on) values ($1, $2, $3, $4, current_date + $5)";
        await kit.SqlAsync(insert, Guid.CreateVersion7(), anna.Id, "Long ago", area, -400);
        await kit.SqlAsync(insert, Guid.CreateVersion7(), anna.Id, "Yesterday", area, -1);

        foreach (var path in new[] { "/areas?t=" + area.ToString("D"), "/persons?t=" + anna.Id.ToString("D") })
        {
            var page = await (await kit.Client.SendAsync(kit.Get(path, anna.Token))).Content.ReadAsStringAsync();
            Assert.True(page.IndexOf(">Yesterday<", StringComparison.Ordinal) < page.IndexOf(">Long ago<", StringComparison.Ordinal), path);
            // a tab is no part the style turns round (the base's ColumnBoard: ".swap-part .cb-past")
            Assert.DoesNotContain("class=\"swap-part\" data-swap=\"board\"", page);
        }

        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "base", "src", "Base.Ui", "Components", "ColumnBoard", "ColumnBoard.css"));
        var turned = css.Split('\n').Where(line => line.Contains("column-reverse", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(turned);
        foreach (var rule in turned) Assert.StartsWith(".swap-part ", rule.TrimStart());
    }
}
