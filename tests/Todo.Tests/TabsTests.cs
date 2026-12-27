using System.Text.RegularExpressions;
using Xunit;

namespace Todo.Tests;

/// <summary>"Bereiche" and "Personen" show and COUNT only what the reader may see: another person's private area and private tasks stand nowhere.</summary>
public sealed class TabsTests
{
    private static Dictionary<string, string> Tabs(string page) => Regex.Matches(page, "<a class=\"tabbar-item\"[^>]*>(?:(?!</a>).)*?<span>([^<]*)</span><span class=\"tabbar-note\">(\\d+)</span></a>", RegexOptions.Singleline)
        .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    [Fact]
    public async Task The_tabs_of_areas_and_people_never_show_or_count_what_is_private_to_another()
    {
        await using var kit = await AppKit.StartAsync();
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        Guid house = Guid.CreateVersion7(), hidden = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon, sort) values ($1, null, 'Kitchen', 'home', 0), ($2, $3, 'Bens hidden cellar', 'home', 1)", house, hidden, ben.Id);
        const string insert = "insert into item (id, owner_id, title, area_id, assignee_id) values ($1, $2, $3, $4, $5)";
        await kit.SqlAsync(insert, Guid.CreateVersion7(), DBNull.Value, "Wipe the table", house, ben.Id);
        await kit.SqlAsync(insert, Guid.CreateVersion7(), ben.Id, "Bens secret in the kitchen", house, DBNull.Value);
        await kit.SqlAsync(insert, Guid.CreateVersion7(), ben.Id, "Bens secret in the cellar", hidden, DBNull.Value);
        await kit.SqlAsync(insert, Guid.CreateVersion7(), anna.Id, "Annas own", DBNull.Value, DBNull.Value);

        async Task<string> Page(string path)
        {
            var text = await (await kit.Client.SendAsync(kit.Get(path, anna.Token))).Content.ReadAsStringAsync();
            Assert.DoesNotContain("Bens secret", text);
            Assert.DoesNotContain("Bens hidden cellar", text);
            return text;
        }

        var areas = Tabs(await Page("/areas"));
        Assert.Equal("2", areas["Alle"]);
        Assert.Equal("1", areas["Kitchen"]);
        Assert.Equal("1", areas["Ohne Bereich"]);
        await Page("/areas?t=" + hidden.ToString("D"));
        await Page("/areas?t=" + house.ToString("D"));
        var people = Tabs(await Page("/persons?t=" + ben.Id.ToString("D")));
        Assert.Equal("1", people["ben"]);
        Assert.Equal("1", people["Ich"]);
        Assert.Equal("0", people["Niemand"]);
    }
}
