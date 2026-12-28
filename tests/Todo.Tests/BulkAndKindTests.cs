using System.Net;

namespace Todo.Tests;

/// <summary>
/// The kind switcher of the form and the bulk acts of the list, against a real PostgreSQL and through the pages: the chosen kind makes the right item (a checklist with its lines, a project with its steps in order, a chore with
/// its rhythm), and a bulk act never touches an item the person does not see (a guessed id of another person's private item changes nothing).
/// </summary>
public class BulkAndKindTests
{
    private static async Task<(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben)> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return (kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"));
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date)", id, owner, title);
        return id;
    }

    // a day the move accepts (from yesterday up to two years ahead), counted from the real today the app uses
    private static string Ahead(int days) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days).ToString("yyyy-MM-dd");

    [Fact]
    public async Task The_kind_switcher_makes_a_checklist_a_project_and_a_chore()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;

        var list = await kit.PostAsync("/items/new", anna.Token, ("kind", "list"), ("title", "Weekly shop"), ("whose", "household"), ("lines", "Milk\nBread\n\nEggs"));
        Assert.True((int)list.StatusCode is 200 or 302 or 303, list.StatusCode.ToString());
        var project = await kit.PostAsync("/items/new", anna.Token, ("kind", "project"), ("title", "Paint the shed"), ("whose", "household"), ("steps", "Sand\nPrime\nPaint"));
        Assert.True((int)project.StatusCode is 200 or 302 or 303, project.StatusCode.ToString());
        var chore = await kit.PostAsync("/items/new", anna.Token, ("kind", "chore"), ("title", "Water plants"), ("whose", "household"), ("comes", "every"), ("n", "3"), ("unit", "day"));
        Assert.True((int)chore.StatusCode is 200 or 302 or 303, chore.StatusCode.ToString());

        Assert.Equal("checklist", await kit.SqlAsync("select holds from item where title = 'Weekly shop' and parent_id is null"));
        Assert.Equal(3L, await kit.SqlAsync("select count(*) from item k join item p on p.id = k.parent_id where p.title = 'Weekly shop'"));
        Assert.Equal("project", await kit.SqlAsync("select holds from item where title = 'Paint the shed' and parent_id is null"));
        Assert.Equal("Sand", await kit.SqlAsync("select k.title from item k join item p on p.id = k.parent_id where p.title = 'Paint the shed' order by k.position limit 1"));
        Assert.Equal("every", await kit.SqlAsync("select rule_kind from item where title = 'Water plants'"));
        Assert.Equal(DBNull.Value, await kit.SqlAsync("select holds from item where title = 'Water plants'"));
    }

    [Fact]
    public async Task A_task_made_by_the_switcher_has_no_rhythm_and_no_lines()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        await kit.PostAsync("/items/new", anna.Token, ("kind", "task"), ("title", "Call the plumber"), ("whose", "household"), ("lines", "ignored"), ("comes", "every"), ("n", "3"), ("unit", "day"));
        Assert.Equal(DBNull.Value, await kit.SqlAsync("select rule_kind from item where title = 'Call the plumber'"));
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item where parent_id is not null"));
    }

    [Fact]
    public async Task A_bulk_act_never_touches_an_item_the_person_does_not_see()
    {
        var (kit, anna, ben) = await StartAsync();
        await using var _ = kit;
        var mine = await ItemAsync(kit, anna.Id, "Anna's own");
        var household = await ItemAsync(kit, null, "For the house");
        var secret = await ItemAsync(kit, ben.Id, "Ben's private");

        await kit.PostAsync("/items/bulk", anna.Token, ("do", "done"), ("id", mine.ToString()), ("id", household.ToString()), ("id", secret.ToString()));
        Assert.Equal("done", await kit.SqlAsync("select state from item where id = $1", mine));
        Assert.Equal("done", await kit.SqlAsync("select state from item where id = $1", household));
        Assert.Equal("open", await kit.SqlAsync("select state from item where id = $1", secret));

        var move = await kit.PostAsync($"/items/bulk/move?id={secret}", anna.Token, ("id", secret.ToString()), ("day", Ahead(30)));
        Assert.NotEqual(HttpStatusCode.InternalServerError, move.StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and due_on = current_date", secret));

        await kit.PostAsync("/items/bulk", anna.Token, ("do", "delete"), ("id", secret.ToString()));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is null", secret));
    }

    [Fact]
    public async Task A_bulk_delete_that_skips_items_says_so_in_its_hint()
    {
        var (kit, anna, ben) = await StartAsync();
        await using var _ = kit;
        var mine = await ItemAsync(kit, anna.Id, "Anna's own");
        var secret = await ItemAsync(kit, ben.Id, "Ben's private");
        static string Cookies(HttpResponseMessage r) => string.Join(";", r.Headers.TryGetValues("Set-Cookie", out var v) ? v : []);

        var none = await kit.PostAsync("/items/bulk", anna.Token, ("do", "delete"), ("id", secret.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, none.StatusCode);
        Assert.Contains("hint.skipped_one", Cookies(none));

        var mixed = await kit.PostAsync("/items/bulk", anna.Token, ("do", "delete"), ("id", mine.ToString()), ("id", secret.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, mixed.StatusCode);
        Assert.Contains("hint.deleted_skipped", Cookies(mixed));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is not null", mine));
    }

    [Fact]
    public async Task The_bulk_dialog_keeps_its_items_when_a_field_error_shows_it_again()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var mine = await ItemAsync(kit, anna.Id, "Anna's own");

        // the dialog posts to an address that carries the ids; "Date" with an empty field answers the dialog again, still holding the item
        var dialog = await (await kit.Client.SendAsync(kit.Get($"/items/bulk/move?id={mine}", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains($"action=\"/items/bulk/move?id={mine}&amp;next=%2F\"", dialog);
        var again = await kit.PostAsync($"/items/bulk/move?id={mine}", anna.Token, ("id", mine.ToString()), ("dayq", "date"), ("day", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        var html = await again.Content.ReadAsStringAsync();
        Assert.Contains($"value=\"{mine}\"", html);
        Assert.Contains($"action=\"/items/bulk/move?id={mine}&amp;next=%2F\"", html);
    }

    [Fact]
    public async Task The_planning_fields_of_the_dialog_are_saved_and_an_edit_changes_them()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var made = await kit.PostAsync("/items/new", anna.Token, ("kind", "task"), ("title", "Prune roses"), ("whose", "household"), ("minutes", "90"), ("priority", "1"), ("min_part", "30"), ("splittable", "1"), ("not_before", "2030-05-01"), ("no_reminder", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        const string row = "select priority::text || '/' || coalesce(min_part_minutes::text, '-') || '/' || splittable::text || '/' || coalesce(not_before::text, '-') || '/' || no_reminder::text from item where title = 'Prune roses'";
        Assert.Equal("1/30/true/2030-05-01/true", await kit.SqlAsync(row));
        var id = (Guid)(await kit.SqlAsync("select id from item where title = 'Prune roses'"))!;

        // the edit dialog shows the values (in "Mehr", which starts open because they are set), and a save that sends them back keeps them
        var html = await (await kit.Client.SendAsync(kit.Get($"/items/{id}/edit", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("name=\"min_part\"", html);
        Assert.Contains("value=\"2030-05-01\"", html);
        Assert.Contains("class=\"form-more\" open", html);

        // an edit that changes them: priority last, no piece size, not cut, no date, reminders on
        var edit = await kit.PostAsync($"/items/{id}/edit", anna.Token, ("title", "Prune roses"), ("whose", "household"), ("minutes", "90"), ("comes", "once"), ("n", "7"), ("unit", "day"), ("area", ""), ("version", "1"), ("priority", "3"));
        Assert.Equal(HttpStatusCode.SeeOther, edit.StatusCode);
        Assert.Equal("3/-/false/-/false", await kit.SqlAsync(row));
    }

    [Fact]
    public async Task Move_and_bulk_acts_lead_back_to_where_the_person_was_and_a_foreign_next_leads_to_All()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var mine = await ItemAsync(kit, anna.Id, "Anna's own");

        // one press on a day of the calendar; "Heute" and "Ohne Tag" are its keys
        var card = await (await kit.Client.SendAsync(kit.Get($"/items/bulk/move?id={mine}&next=%2F", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("data-at-once", card);
        Assert.Contains("value=\"today\"", card);
        Assert.Contains("value=\"none\"", card);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/bulk/move?id={mine}", anna.Token, ("id", mine.ToString()), ("to", "none"), ("next", "/"))).StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and due_on is null", mine));
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/bulk/move?id={mine}", anna.Token, ("id", mine.ToString()), ("to", "today"), ("day", ""), ("next", "/"))).StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and due_on is not null", mine));

        var onItem = await kit.PostAsync($"/items/bulk/move?id={mine}", anna.Token, ("id", mine.ToString()), ("day", Ahead(30)), ("next", $"/items/{mine}"));
        Assert.Equal(HttpStatusCode.SeeOther, onItem.StatusCode);
        Assert.Equal($"/items/{mine}", onItem.Headers.Location!.OriginalString);

        var filtered = await kit.PostAsync($"/items/bulk/move?id={mine}", anna.Token, ("id", mine.ToString()), ("day", Ahead(31)), ("next", "/items?kind=chore"));
        Assert.Equal("/items?kind=chore", filtered.Headers.Location!.OriginalString);
        var done = await kit.PostAsync("/items/bulk", anna.Token, ("do", "done"), ("id", mine.ToString()), ("next", "/items?kind=chore"));
        Assert.Equal("/items?kind=chore", done.Headers.Location!.OriginalString);
        var ask = await kit.PostAsync("/items/bulk", anna.Token, ("do", "area"), ("id", mine.ToString()), ("next", "/items?kind=chore"));
        Assert.Equal($"/items/bulk/area?id={mine}&next=" + Uri.EscapeDataString("/items?kind=chore"), ask.Headers.Location!.OriginalString);

        var foreign = await kit.PostAsync($"/items/bulk/move?id={mine}", anna.Token, ("id", mine.ToString()), ("day", Ahead(32)), ("next", "https://evil.example"));
        Assert.Equal("/", foreign.Headers.Location!.OriginalString);
        var foreignBar = await kit.PostAsync("/items/bulk", anna.Token, ("do", "done"), ("id", mine.ToString()), ("next", "https://evil.example"));
        Assert.Equal("/", foreignBar.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_capture_from_All_stays_on_All_and_shows_the_new_item()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;

        var capture = await kit.PostAsync("/capture", anna.Token, ("text", "Take out the bins tomorrow 18:00"), ("next", "/"));
        Assert.Equal(HttpStatusCode.SeeOther, capture.StatusCode);
        var to = capture.Headers.Location!.OriginalString;
        Assert.StartsWith("/?added=", to);
        var all = await kit.Client.SendAsync(kit.Get(to, anna.Token));
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Contains("Take out the bins", await all.Content.ReadAsStringAsync());
    }
}
