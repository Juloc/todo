using System.Net;
using System.Text.RegularExpressions;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Todo.Tests;

/// <summary>
/// An item opened from Today keeps Today marked in the phone pill (base decision 570), and the toast of a delete names the item when the person may read it (decision 571). Against a real PostgreSQL.
/// </summary>
public class PhoneFixTests
{
    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date)", id, owner, title);
        return id;
    }

    /// <summary>The paths of the pill's tabs that are marked as the current place.</summary>
    private static string[] MarkedTabs(string html) =>
        [.. Regex.Matches(html, "<a[^>]*class=\"tab\"[^>]*>").Select(m => m.Value).Where(t => t.Contains("aria-current=\"page\"")).Select(t => Regex.Match(t, "href=\"([^\"]*)\"").Groups[1].Value)];

    private static async Task<string[]> PillAsync(AppKit kit, string url, string token)
    {
        var response = await kit.Client.SendAsync(kit.Get(url, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return MarkedTabs(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_item_opened_from_today_keeps_today_marked_and_a_wrong_from_keeps_all()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var item = await ItemAsync(kit, null, "Water the plants");

        Assert.Equal(["/"], await PillAsync(kit, $"/items/{item}/window", anna.Token));
        Assert.Equal(["/"], await PillAsync(kit, $"/items/{item}/window?from=/", anna.Token));
        Assert.Equal(["/"], await PillAsync(kit, $"/items/{item}/window?from=/items", anna.Token));
        Assert.Equal(["/"], await PillAsync(kit, $"/items/{item}/window?from=/items%3Fkind%3Dchore", anna.Token));
        Assert.Equal(["/"], await PillAsync(kit, $"/items/{item}/window?from=https://evil.example", anna.Token));
    }

    /// <summary>Deletes the item on its own page and returns the page the redirect leads to, with the toast.</summary>
    private static async Task<string> DeleteThenPageAsync(AppKit kit, string token, Guid item)
    {
        var deleted = await kit.PostAsync($"/items/{item}/delete", token, ("version", "1"), ("next", "/items"));
        Assert.Equal(HttpStatusCode.SeeOther, deleted.StatusCode);
        var hint = deleted.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]).First(v => v.StartsWith(Cookies.HintName(new AppId(TodoHost.AppIdValue), https: false) + "="));
        var request = kit.Get("/", token);
        request.Headers.Remove("Cookie");
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), https: false) + "=" + token + "; " + hint);
        return await (await kit.Client.SendAsync(request)).Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task The_delete_toast_names_the_item_cut_and_escaped()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");

        var page = await DeleteThenPageAsync(kit, anna.Token, await ItemAsync(kit, null, "Milch kaufen"));
        Assert.Contains("Milch kaufen", page);
        Assert.Contains("gelöscht", page);

        var long60 = new string('x', 60);
        page = await DeleteThenPageAsync(kit, anna.Token, await ItemAsync(kit, null, long60));
        Assert.Contains(new string('x', 39) + "…", page);
        Assert.DoesNotContain(new string('x', 41), page);

        page = await DeleteThenPageAsync(kit, anna.Token, await ItemAsync(kit, null, "<b>fett</b>"));
        Assert.Contains("&lt;b&gt;fett&lt;/b&gt;", page);
        Assert.DoesNotContain("<b>fett</b>", page);
    }

    [Fact]
    public async Task The_name_of_another_persons_private_deleted_item_is_not_given()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var secret = await ItemAsync(kit, anna.Id, "Private errand");
        var shared = await ItemAsync(kit, null, "Household thing");
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{secret}/delete", anna.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{shared}/delete", anna.Token, ("version", "1"))).StatusCode);

        async Task<string?> NameAsync(Guid person, string role, string name, Guid item)
        {
            await using var scope = kit.App.Services.CreateAsyncScope();
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            var caller = await request.ResolveCallerAsync(person == anna.Id ? anna.Token : ben.Token, CancellationToken.None);
            return await scope.ServiceProvider.GetRequiredService<Base.Ui.IHintNames>().NameOf("item", item, caller!, CancellationToken.None);
        }

        Assert.Equal("Private errand", await NameAsync(anna.Id, "admin", "anna", secret));
        Assert.Null(await NameAsync(ben.Id, "member", "ben", secret));
        Assert.Equal("Household thing", await NameAsync(ben.Id, "member", "ben", shared));
        Assert.Null(await NameAsync(ben.Id, "member", "ben", Guid.NewGuid()));
        await using var other = kit.App.Services.CreateAsyncScope();
        Assert.Null(await other.ServiceProvider.GetRequiredService<Base.Ui.IHintNames>().NameOf("area", shared, default!, CancellationToken.None));
    }
}
