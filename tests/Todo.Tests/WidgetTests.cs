using System.Net;
using System.Text.Json;
using Base.Ui;

namespace Todo.Tests;

/// <summary>The widget "Due today" (SHELL-04): told in /api/about without its permission, shows only what the person sees (the one visibility condition), per size, and its tick settles like a tick on Today.</summary>
public class WidgetTests
{
    private static string Ask(string size) { var (w, h) = WidgetSize.Cells(size); return WidgetSize.Query(w, h); }

    /// <summary>The tile as the desk's frame asks for it: the word <paramref name="size"/> and its cells (decisions 900 and 968).</summary>
    private static async Task<string> WidgetAsync(AppKit kit, string token, string size)
    {
        var request = kit.Get("/widgets/today" + Ask(size), token);
        request.Headers.Add("Accept", "text/html");
        var response = await kit.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task The_widget_is_listed_in_about_with_its_sizes_and_path_and_without_a_permission()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var about = JsonDocument.Parse(await kit.Client.GetStringAsync("/api/about")).RootElement;
        var w = Assert.Single(about.GetProperty("widgets").EnumerateArray());
        Assert.Equal("today", w.GetProperty("id").GetString());
        Assert.Equal("/widgets/today", w.GetProperty("path").GetString());
        Assert.Equal(["1x1", "2x1", "2x2"], w.GetProperty("sizes").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal("Heute fällig", w.GetProperty("name").GetProperty("de").GetString());
        Assert.False(w.TryGetProperty("permission", out _));
    }

    [Fact]
    public async Task The_large_widget_with_more_than_six_items_and_some_late_shows_both_how_many_more_and_how_many_late()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        for (var n = 0; n < 8; n++)
            await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, null, $2, current_date - $3)", Guid.NewGuid(), "Chore " + n, n < 2 ? 2 : 0);
        var large = await WidgetAsync(kit, anna.Token, WidgetSize.Large);
        Assert.Contains("2 weitere", large);
        Assert.Contains("2 überfällig", large);
    }

    [Fact]
    public async Task The_widget_shows_what_is_due_for_the_person_only_per_size_and_a_tick_in_it_completes_the_item()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var mine = Guid.NewGuid();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, null, 'Water the plants', current_date), ($2, $3, 'Secret of Ben', current_date), ($4, null, 'Sweep one', current_date - 2), ($5, null, 'Sweep two', current_date), ($6, null, 'Sweep three', current_date), ($7, null, 'Sweep four', current_date)",
            mine, Guid.NewGuid(), ben.Id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var small = await WidgetAsync(kit, anna.Token, WidgetSize.Small);
        Assert.Contains("wg-s-1x1", small);
        Assert.DoesNotContain("Secret of Ben", small);
        Assert.Contains("<b>5</b>", small);                                                      // five due for Anna, not Ben's private one
        var wide = await WidgetAsync(kit, anna.Token, WidgetSize.Wide);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(wide, "class=\"tick-row[ \"]").Count);
        var large = await WidgetAsync(kit, anna.Token, WidgetSize.Large);
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(large, "class=\"tick-row[ \"]").Count);
        Assert.Contains("1 überfällig", large);
        Assert.Contains("/items/" + mine.ToString("D") + "/done", large);
        Assert.Contains("Secret of Ben", await WidgetAsync(kit, ben.Token, WidgetSize.Large));

        // the tick leads back to the same tile: the address in the form draws the size it was pressed in
        Assert.Contains("wg-s-2x1", wide);
        Assert.Contains("/widgets/today" + Ask(WidgetSize.Wide), WebUtility.HtmlDecode(wide));
        Assert.Contains("wg-s-2x2", large);
        Assert.Contains("/widgets/today" + Ask(WidgetSize.Large), WebUtility.HtmlDecode(large));

        var done = await kit.PostAsync("/items/" + mine.ToString("D") + "/done", anna.Token, ("cid", Guid.NewGuid().ToString("D")), ("next", "/widgets/today" + Ask(WidgetSize.Wide)));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.StartsWith("/widgets/today" + Ask(WidgetSize.Wide), done.Headers.Location!.OriginalString);
        Assert.Equal(1, Convert.ToInt32(await kit.SqlAsync("select count(*) from completion where item_id = $1 and done_by = $2", mine, anna.Id)));
    }
}
