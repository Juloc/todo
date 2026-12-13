using System.Net;

namespace Todo.Tests;

/// <summary>
/// The list "All" as an explorer table (UI-17 to UI-22), and the settings overview (UI-12): the order and the search of the list, a row opens the item's own page with its way back, an item that is somebody else's private one
/// is not found (DATA-03), and the settings page names the app's areas.
/// </summary>
public class ListViewTests
{
    private static async Task<string> PageAsync(AppKit kit, string path, string token)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task The_list_searches_the_title_and_orders_by_a_header_and_a_wrong_key_is_the_due_day()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var ben = await kit.AddPersonAsync("ben", "member");
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, null, 'Zebra crossing', current_date + 5), ($2, null, 'Apple tree', current_date + 9), ($3, null, 'Mop the floor', current_date + 1)",
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

        var byDue = await PageAsync(kit, "/items?sort=due&dir=asc", ben.Token);
        Assert.True(byDue.IndexOf("Mop the floor", StringComparison.Ordinal) < byDue.IndexOf("Zebra crossing", StringComparison.Ordinal));
        Assert.True(byDue.IndexOf("Zebra crossing", StringComparison.Ordinal) < byDue.IndexOf("Apple tree", StringComparison.Ordinal));
        var byDueDesc = await PageAsync(kit, "/items?sort=due&dir=desc", ben.Token);
        Assert.True(byDueDesc.IndexOf("Apple tree", StringComparison.Ordinal) < byDueDesc.IndexOf("Mop the floor", StringComparison.Ordinal));
        var byKey = await PageAsync(kit, "/items?sort=%27%3B+drop+table+item%3B--", ben.Token);       // a key the list does not offer is the due day (the list's own order), never SQL
        Assert.True(byKey.IndexOf("Mop the floor", StringComparison.Ordinal) < byKey.IndexOf("Zebra crossing", StringComparison.Ordinal));
        var byTitle = await PageAsync(kit, "/items?sort=title&dir=asc", ben.Token);
        Assert.True(byTitle.IndexOf("Apple tree", StringComparison.Ordinal) < byTitle.IndexOf("Zebra crossing", StringComparison.Ordinal));

        var found = await PageAsync(kit, "/items?q=mop", ben.Token);
        Assert.Contains("Mop the floor", found);
        Assert.DoesNotContain("Zebra crossing", found);
        Assert.DoesNotContain("Mop the floor", await PageAsync(kit, "/items?q=100%25_", ben.Token));       // % and _ are plain letters in a search
    }

    [Fact]
    public async Task After_a_start_the_first_page_that_is_not_Heute_shows_the_menu_counts()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var ben = await kit.AddPersonAsync("ben", "member");
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, null, 'Due one', current_date), ($2, null, 'Due two', current_date), ($3, null, 'Due three', current_date)", Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        // no count is noted yet (a fresh start): the item page and the settings are not Heute, Eingang or Demnaechst, and still show Heute's number
        var settings = await PageAsync(kit, "/settings", ben.Token);
        Assert.Matches("""<span[^>]*>3</span>""", settings);
    }

    [Fact]
    public async Task A_row_opens_the_items_own_page_with_the_way_back_and_another_persons_private_item_is_not_found()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var mine = Guid.CreateVersion7();
        var secret = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Plan the surprise', current_date), ($3, $2, 'Private errand', current_date)", mine, anna.Id, secret);

        var list = await PageAsync(kit, "/items", anna.Token);
        Assert.Contains($"/items/{mine}?from=%2Fitems", list);
        Assert.DoesNotContain("side-panel", list);
        var page = await PageAsync(kit, $"/items/{mine}?from=%2Finbox", anna.Token);
        Assert.Contains("Plan the surprise", page);
        Assert.Contains("href=\"/inbox\"", page);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{mine}/panel", anna.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{secret}", ben.Token))).StatusCode);
    }

    [Fact]
    public async Task The_settings_page_lists_the_areas_of_the_app_and_each_area_is_in_the_settings_menu()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var ben = await kit.AddPersonAsync("ben", "member");
        var settings = await PageAsync(kit, "/settings", ben.Token);
        foreach (var path in new[] { "/settings/areas", "/settings/away", "/settings/calendar", "/settings/reminders", "/settings/ai-todo" }) Assert.Contains($"href=\"{path}\"", settings);
        // the areas are in the app's own menu (base dev.71, UI-12): an area page has no menu of its own and its way back is /settings
        Assert.Contains("href=\"/settings\"", await PageAsync(kit, "/settings/areas", ben.Token));
    }

    [Fact]
    public async Task New_and_edit_open_as_a_dialog_over_the_list_and_another_persons_private_item_does_not()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var secret = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Private errand', current_date), ($3, null, 'Mop the floor', current_date)", secret, anna.Id, Guid.CreateVersion7());

        // the list's "Neu" opens the dialog page over the list with script (base DialogHost, decision 483) and is a page of its own without it
        var list = await PageAsync(kit, "/items", anna.Token);
        Assert.Matches("href=\"/items/new[^\"]*\"[^>]*data-dialog", list);
        Assert.DoesNotContain("<dialog class=\"sheet\"", list);
        var fresh = await PageAsync(kit, "/items/new", anna.Token);
        Assert.Contains("<dialog class=\"sheet", fresh);
        Assert.Contains("action=\"/items/new\"", fresh);

        Assert.Contains($"action=\"/items/{secret}/edit\"", await PageAsync(kit, $"/items/{secret}/edit", anna.Token));
        var other = await kit.Client.SendAsync(kit.Get($"/items/{secret}/edit", ben.Token));   // not his: not found, no form (DATA-03)
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }
}
