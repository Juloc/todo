using System.Net;

namespace Todo.Tests;

/// <summary>
/// The bin of the items (decision 484): a delete posts at once, the item leaves every list and its own page, stays 30 days and the Undo brings it back; a person who cannot see the item cannot restore it,
/// and the purge removes only what is older than 30 days. Against a real PostgreSQL.
/// </summary>
public class BinTests
{
    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date)", id, owner, title);
        return id;
    }

    private static async Task<string> PageAsync(AppKit kit, string path, string token) => await (await kit.Client.SendAsync(kit.Get(path, token))).Content.ReadAsStringAsync();

    [Fact]
    public async Task A_deleted_item_leaves_the_lists_and_comes_back_with_the_undo_within_thirty_days()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var item = await ItemAsync(kit, null, "Water the plants");

        var deleted = await kit.PostAsync($"/items/{item}/delete", anna.Token, ("version", "1"), ("next", "/items"));
        Assert.Equal(HttpStatusCode.SeeOther, deleted.StatusCode);
        Assert.IsType<DateTime>(await kit.SqlAsync("select deleted_at from item where id = $1", item));        // the row stays
        Assert.DoesNotContain("Water the plants", await PageAsync(kit, "/", anna.Token));
        Assert.DoesNotContain("Water the plants", await PageAsync(kit, "/", anna.Token));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{item}/window", anna.Token))).StatusCode);

        var restored = await kit.PostAsync($"/items/restore?id={item}", anna.Token, ("next", "/items"));
        Assert.Equal(HttpStatusCode.SeeOther, restored.StatusCode);
        Assert.Contains("Water the plants", await PageAsync(kit, "/", anna.Token));
        Assert.IsType<DBNull>(await kit.SqlAsync("select deleted_at from item where id = $1", item));
    }

    [Fact]
    public async Task A_deleted_line_of_a_checklist_leaves_the_page_and_comes_back_with_the_undo()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        Guid list = Guid.CreateVersion7(), line = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, title, holds) values ($1, 'Holiday bag', 'checklist')", list);
        await kit.SqlAsync("insert into item (id, parent_id, title, state) values ($1, $2, 'Sun cream', 'done'), ($3, $2, 'Towels', 'open')", line, list, Guid.CreateVersion7());

        var deleted = await kit.PostAsync($"/items/{list}/lines", anna.Token, ("do", "delete"), ("line", line.ToString()), ("next", $"/items/{list}"));
        Assert.Contains($"/items/restore?id={line}", Uri.UnescapeDataString(string.Join(";", deleted.Headers.GetValues("Set-Cookie"))));
        var without = await PageAsync(kit, $"/items/{list}/window", anna.Token);
        Assert.DoesNotContain("Sun cream", without);
        Assert.Contains("Towels", without);

        await kit.PostAsync($"/items/restore?id={line}", anna.Token, ("next", $"/items/{list}"));
        Assert.Contains("Sun cream", await PageAsync(kit, $"/items/{list}/window", anna.Token));
        Assert.Equal("done", await kit.SqlAsync("select state from item where id = $1", line));        // its tick is kept
    }

    [Fact]
    public async Task The_toast_of_a_bulk_delete_counts_and_one_item_says_it_plainly()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var one = await ItemAsync(kit, null, "First thing");
        var two = await ItemAsync(kit, null, "Second thing");
        var three = await ItemAsync(kit, null, "Third thing");

        static string Cookies(HttpResponseMessage r) => Uri.UnescapeDataString(string.Join(";", r.Headers.TryGetValues("Set-Cookie", out var v) ? v : []));
        var many = Cookies(await kit.PostAsync("/items/bulk", anna.Token, ("do", "delete"), ("id", one.ToString()), ("id", two.ToString()), ("next", "/items")));
        Assert.Contains("hint.deleted_n|n=2", many);      // the count travels as a number
        var single = Cookies(await kit.PostAsync("/items/bulk", anna.Token, ("do", "delete"), ("id", three.ToString()), ("next", "/items")));
        Assert.Contains("hint.deleted|", single);
        Assert.DoesNotContain("hint.deleted_n", single);      // "1 items deleted" would be wrong
    }

    [Fact]
    public async Task The_undo_of_a_bulk_delete_brings_back_all_of_them_and_too_old_ones_stay_gone()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var one = await ItemAsync(kit, null, "First thing");
        var two = await ItemAsync(kit, null, "Second thing");

        var deleted = await kit.PostAsync("/items/bulk", anna.Token, ("do", "delete"), ("id", one.ToString()), ("id", two.ToString()), ("next", "/items"));
        Assert.Equal(HttpStatusCode.SeeOther, deleted.StatusCode);
        Assert.Equal(2L, (long)(await kit.SqlAsync("select count(*) from item where deleted_at is not null"))!);
        var at = new DateTimeOffset((DateTime)(await kit.SqlAsync("select deleted_at from item where id = $1", one))!).ToUnixTimeMilliseconds();

        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/restore?at={at}", anna.Token)).StatusCode);
        Assert.Equal(0L, (long)(await kit.SqlAsync("select count(*) from item where deleted_at is not null"))!);

        // thirty days are over: the item is not taken back
        await kit.SqlAsync("update item set deleted_at = now() - interval '31 days' where id = $1", one);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/items/restore?id={one}", anna.Token)).StatusCode);
    }

    [Fact]
    public async Task A_person_who_cannot_see_an_item_cannot_delete_or_restore_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var secret = await ItemAsync(kit, anna.Id, "Private errand");

        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/items/{secret}/delete", ben.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{secret}/delete", anna.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/items/restore?id={secret}", ben.Token)).StatusCode);
        Assert.IsType<DateTime>(await kit.SqlAsync("select deleted_at from item where id = $1", secret));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/restore?id={secret}", anna.Token)).StatusCode);
    }

    [Fact]
    public async Task The_owner_key_is_the_owner_or_the_household_key_and_follows_a_change_of_for_whom()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var mine = await ItemAsync(kit, anna.Id, "Mine");
        var shared = await ItemAsync(kit, null, "Ours");
        Assert.Equal(anna.Id, (Guid)(await kit.SqlAsync("select owner_key from item where id = $1", mine))!);
        Assert.Equal(Todo.Logic.BinKeys.Household, (Guid)(await kit.SqlAsync("select owner_key from item where id = $1", shared))!);
        await kit.SqlAsync("update item set owner_id = null where id = $1", mine);
        Assert.Equal(Todo.Logic.BinKeys.Household, (Guid)(await kit.SqlAsync("select owner_key from item where id = $1", mine))!);
        await kit.SqlAsync("update item set owner_id = $2 where id = $1", shared, anna.Id);
        Assert.Equal(anna.Id, (Guid)(await kit.SqlAsync("select owner_key from item where id = $1", shared))!);
    }

    [Fact]
    public async Task A_private_item_that_is_only_shared_is_not_deleted_or_restored_by_the_other_person_but_a_household_item_is_by_any()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var secret = await ItemAsync(kit, anna.Id, "Shared errand");
        await kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", secret, ben.Id);
        var ours = await ItemAsync(kit, null, "Household chore");

        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync($"/items/{secret}/delete", ben.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{ours}/delete", ben.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/restore?id={ours}", anna.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{secret}/delete", anna.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/items/restore?id={secret}", ben.Token)).StatusCode);
        Assert.IsType<DateTime>(await kit.SqlAsync("select deleted_at from item where id = $1", secret));
        var at = new DateTimeOffset((DateTime)(await kit.SqlAsync("select deleted_at from item where id = $1", secret))!).ToUnixTimeMilliseconds();
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/items/restore?at={at}", ben.Token)).StatusCode);
    }
}
