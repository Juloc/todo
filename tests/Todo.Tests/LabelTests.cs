using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Todo.Tests;

/// <summary>
/// Labels against a real PostgreSQL (docs/ARCHITECTURE.md, sections 3, 5 and 6): another person's private label never shows, is never set and never shows on a shared item; the household's labels follow the
/// <c>areas.write</c> rule of areas; the capture line sets labels and the priority; migration 011 applies on an empty and on a seeded database.
/// </summary>
public class LabelTests
{
    private sealed record World(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();
    }

    private static async Task<World> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return new World(kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"));
    }

    private static async Task<Guid> LabelAsync(AppKit kit, Guid? owner, string name, int colour = 0)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, $2, $3, $4)", id, owner, name, (short)colour);
        return id;
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, $3)", id, owner, title);
        return id;
    }

    private static async Task<string> PageAsync(AppKit kit, string path, string token) => await (await kit.Client.SendAsync(kit.Get(path, token))).Content.ReadAsStringAsync();

    private static async Task<long> CountAsync(AppKit kit, string sql, params object?[] args) => (long)(await kit.SqlAsync(sql, args))!;

    [Fact]
    public async Task A_refused_label_on_a_new_item_is_a_field_error_with_nothing_saved()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bens = await LabelAsync(k, w.Ben.Id, "Bens only");
        var title = "Label check";
        var refused = await k.PostAsync("/items/new", w.Anna.Token, ("kind", "task"), ("title", title), ("whose", "household"), ("labels_set", "1"), ("labels", bens.ToString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where title = $1", title));

        // saving again without the refused label makes exactly one item
        var again = await k.PostAsync("/items/new", w.Anna.Token, ("kind", "task"), ("title", title), ("whose", "household"), ("labels_set", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, again.StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where title = $1", title));
    }

    [Fact]
    public async Task The_edit_dialog_of_a_label_and_of_an_area_has_its_own_form_id_so_its_save_never_meets_the_add_form_under_it()
    {
        // the dialog is put into the page it opens over (base DialogHost); a button names its form by id, so two forms with one id sent "Save" to the add form (13 Dec)
        await using var w = await StartAsync();
        var k = w.Kit;
        var label = await LabelAsync(k, null, "Errands");
        var area = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        foreach (var (list, edit, id) in new[] { ("/settings/labels/new", $"/settings/labels/{label}", "label-form"), ("/settings/areas/new", $"/settings/areas/{area}", "area-form") })
        {
            Assert.Contains($"id=\"{id}\"", await PageAsync(k, list, w.Anna.Token));
            var dialog = await PageAsync(k, edit, w.Anna.Token);
            Assert.DoesNotContain($"id=\"{id}\"", dialog);
            Assert.DoesNotContain($"form=\"{id}\"", dialog);
        }
    }

    [Fact]
    public async Task Another_persons_private_label_is_never_listed_and_never_changed_or_removed()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var shared = await LabelAsync(k, null, "Errands");
        var annas = await LabelAsync(k, w.Anna.Id, "Annas secret");
        var bens = await LabelAsync(k, w.Ben.Id, "Bens own");
        var ben = await PageAsync(k, "/settings/labels", w.Ben.Token);
        Assert.Contains("Errands", ben);
        Assert.Contains("Bens own", ben);
        Assert.DoesNotContain("Annas secret", ben);
        Assert.DoesNotContain("Bens own", await PageAsync(k, "/settings/labels", w.Anna.Token));
        // a guessed id is not found, on the page that changes it, on its post and on the removal
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/settings/labels/{annas}", w.Ben.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/settings/labels/{annas}", w.Ben.Token, ("name", "Mine now"), ("colour", "3"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/settings/labels/{annas}/delete", w.Ben.Token)).StatusCode);
        Assert.Equal("Annas secret", await k.SqlAsync("select name from label where id = $1", annas));
        // the own label changes (name and colour) and goes
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/settings/labels/{bens}", w.Ben.Token, ("name", "Bens renamed"), ("colour", "7"))).StatusCode);
        Assert.Equal((short)7, await k.SqlAsync("select colour from label where id = $1", bens));
        Assert.Equal("Bens renamed", await k.SqlAsync("select name from label where id = $1", bens));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/settings/labels/{bens}/delete", w.Ben.Token)).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from label where id = $1", bens));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from label where id = $1", shared));
    }

    [Fact]
    public async Task A_new_label_needs_a_free_name_and_a_colour_of_the_ten()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/labels/new", w.Ben.Token, ("name", "Errands"), ("colour", "9"), ("whose", "household"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/labels/new", w.Ben.Token, ("name", "Mine"), ("colour", "1"), ("whose", "mine"))).StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from label where owner_id is null"));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from label where owner_id = $1", w.Ben.Id));
        // the name is taken (without regard to case) for the household; the same name private to another person is fine
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/labels/new", w.Anna.Token, ("name", "ERRANDS"), ("colour", "1"), ("whose", "household"))).StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/labels/new", w.Anna.Token, ("name", "Plain"), ("colour", "10"), ("whose", "mine"))).StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/labels/new", w.Anna.Token, ("name", "@bad"), ("colour", "1"), ("whose", "mine"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/labels/new", w.Anna.Token, ("name", "mine"), ("colour", "1"), ("whose", "mine"))).StatusCode);
        Assert.Equal(2L, await CountAsync(k, "select count(*) from label where lower(name) = 'mine'"));
    }

    [Fact]
    public async Task A_person_without_the_right_to_write_areas_cannot_change_a_household_label()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var reader = await k.AddPersonAsync("rita", "reader");          // a role the app gives no permission
        var shared = await LabelAsync(k, null, "Errands");
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync($"/settings/labels/{shared}", reader.Token, ("name", "Renamed"), ("colour", "3"))).StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync($"/settings/labels/{shared}/delete", reader.Token)).StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/labels/new", reader.Token, ("name", "New"), ("colour", "3"), ("whose", "household"))).StatusCode);
        Assert.Equal("Errands", await k.SqlAsync("select name from label where id = $1", shared));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from label"));
        // a member (areas.write, like areas) may rename a household label
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/settings/labels/{shared}", w.Ben.Token, ("name", "Errands and more"), ("colour", "3"))).StatusCode);
    }

    [Fact]
    public async Task A_private_label_of_another_person_never_shows_on_a_shared_item_and_is_never_set_by_a_guess()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null, "Call the plumber");
        var shared = await LabelAsync(k, null, "Errands");
        var annas = await LabelAsync(k, w.Anna.Id, "Annas secret");
        await k.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2), ($1, $3)", item, shared, annas);
        async Task<string[]> NamesAsync(Guid person, params Guid[] items)
        {
            await using var conn = await k.OpenAsync();
            await using var cmd = new NpgsqlCommand(Todo.Services.Labels.OfItems, conn);
            cmd.Parameters.Add(new NpgsqlParameter { Value = person });
            cmd.Parameters.Add(new NpgsqlParameter { Value = items });
            await using var r = await cmd.ExecuteReaderAsync(Ct);
            var names = new List<string>();
            while (await r.ReadAsync(Ct)) names.Add(r.GetString(2));
            return [.. names];
        }
        Assert.Equal(["Annas secret", "Errands"], await NamesAsync(w.Anna.Id, item));
        Assert.Equal(["Errands"], await NamesAsync(w.Ben.Id, item));
        // Ben sets his labels on the household item: Anna's private label is not his to use, and it stays on the item
        var bens = await LabelAsync(k, w.Ben.Id, "Bens own");
        Assert.NotNull(await SetAsync(k, w.Ben.Id, item, shared, annas));
        Assert.Null(await SetAsync(k, w.Ben.Id, item, bens));
        Assert.Equal(["Bens own"], await NamesAsync(w.Ben.Id, item));
        Assert.Equal(["Annas secret"], await NamesAsync(w.Anna.Id, item));          // Ben's private label is not Anna's to see
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item_label where item_id = $1 and label_id = $2", item, annas));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_label where item_id = $1 and label_id = $2", item, shared));
        // another person's private item: not found, and nothing read
        var secret = await ItemAsync(k, w.Anna.Id, "Surprise");
        Assert.NotNull(await SetAsync(k, w.Ben.Id, secret, bens));
        Assert.Empty(await NamesAsync(w.Ben.Id, secret));
        await k.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2)", secret, annas);
        Assert.Empty(await NamesAsync(w.Ben.Id, secret));
        Assert.Equal(["Annas secret"], await NamesAsync(w.Anna.Id, secret));
    }

    [Fact]
    public async Task The_filter_by_label_with_a_label_the_caller_cannot_see_shows_nothing_and_the_item_page_names_only_visible_labels()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null, "Call the plumber");
        var other = await ItemAsync(k, null, "Water the plants");
        var shared = await LabelAsync(k, null, "Errands");
        var annas = await LabelAsync(k, w.Anna.Id, "Annas secret");
        await k.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2), ($1, $3)", item, shared, annas);
        // Anna filters by her own label: the item shows; Ben filters by it: nothing shows (not even an error), and he does not see the label named anywhere
        Assert.Contains("Call the plumber", await PageAsync(k, $"/items?label={annas}", w.Anna.Token));
        var ben = await PageAsync(k, $"/items?label={annas}", w.Ben.Token);
        Assert.DoesNotContain("Call the plumber", ben);
        Assert.DoesNotContain("Water the plants", ben);
        Assert.DoesNotContain("Annas secret", ben);
        // the household label filters for both; the item page and the list name only what the reader may use
        var byShared = await PageAsync(k, $"/items?label={shared}", w.Ben.Token);
        Assert.Contains("Call the plumber", byShared);
        Assert.DoesNotContain("Water the plants", byShared);
        Assert.DoesNotContain("Annas secret", await PageAsync(k, $"/items/{item}", w.Ben.Token));
        Assert.Contains("Annas secret", await PageAsync(k, $"/items/{item}", w.Anna.Token));
        Assert.DoesNotContain("Annas secret", await PageAsync(k, "/items", w.Ben.Token));
    }

    private static bool Ticked(string html, Guid label)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html, "<input[^>]*value=\"" + label.ToString("D") + "\"[^>]*>");
        Assert.True(m.Success, "the label's check box is on the page");
        return m.Value.Contains("checked");
    }

    [Fact]
    public async Task After_a_form_error_the_label_chooser_shows_what_was_ticked_not_the_saved_labels()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null, "Call the plumber");
        var a = await LabelAsync(k, null, "Errands");
        var b = await LabelAsync(k, null, "Phone");
        await k.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2)", item, a);
        Assert.True(Ticked(await PageAsync(k, $"/items/{item}/edit", w.Anna.Token), a));
        // an empty title: the page answers with the error and shows B ticked, A not
        var bad = await k.PostAsync($"/items/{item}/edit", w.Anna.Token, ("title", ""), ("whose", "household"), ("comes", "after"), ("n", "7"), ("unit", "day"), ("area", ""), ("version", "1"), ("labels_set", "1"), ("labels", b.ToString()));
        Assert.NotEqual(HttpStatusCode.SeeOther, bad.StatusCode);
        var html = await bad.Content.ReadAsStringAsync();
        Assert.True(Ticked(html, b));
        Assert.False(Ticked(html, a));
        // the chooser was on the form and nothing is ticked: no box is checked
        var none = await (await k.PostAsync($"/items/{item}/edit", w.Anna.Token, ("title", ""), ("whose", "household"), ("comes", "after"), ("n", "7"), ("unit", "day"), ("area", ""), ("version", "1"), ("labels_set", "1"))).Content.ReadAsStringAsync();
        Assert.False(Ticked(none, a));
        Assert.False(Ticked(none, b));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Sets the labels of an item as one person, in a transaction of its own (what the service does); null: written, else the error.</summary>
    private static async Task<Base.Core.Error?> SetAsync(AppKit kit, Guid person, Guid item, params Guid[] labels)
    {
        await using var tx = await Base.Data.SqlTx.BeginAsync(kit.App.Services.GetRequiredService<Base.Data.DataSources>().Write, Ct);
        var problem = await Todo.Services.Labels.SetAsync(tx, person, item, labels, Ct);
        if (problem is null) await tx.CommitAsync(Ct);
        return problem;
    }

    [Fact]
    public async Task The_capture_line_sets_labels_a_person_and_the_priority_and_never_a_label_of_another_person()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var errands = await LabelAsync(k, null, "Errands");
        var phone = await LabelAsync(k, w.Ben.Id, "Phone");
        var annas = await LabelAsync(k, w.Anna.Id, "Annas secret");
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Call the plumber @errands @phone @annas secret !1"), ("next", "/"))).StatusCode);
        var item = (Guid)(await k.SqlAsync("select id from item where title like 'Call the plumber%'"))!;
        Assert.Equal("Call the plumber @annas secret", await k.SqlAsync("select title from item where id = $1", item));
        Assert.Equal((short)1, await k.SqlAsync("select priority from item where id = $1", item));
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item_label where item_id = $1 and label_id in ($2, $3)", item, errands, phone));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_label where label_id = $1", annas));
        // the old @person with no such label, and + person: a household item given to that person
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Mow the lawn +anna !3"), ("next", "/"))).StatusCode);
        Assert.Equal(w.Anna.Id, await k.SqlAsync("select assignee_id from item where title = 'Mow the lawn'"));
        Assert.Equal((short)3, await k.SqlAsync("select priority from item where title = 'Mow the lawn'"));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Sweep @anna"), ("next", "/"))).StatusCode);
        Assert.Equal(w.Anna.Id, await k.SqlAsync("select assignee_id from item where title = 'Sweep'"));
    }

    [Fact]
    public async Task Migration_011_applies_on_an_empty_and_on_a_seeded_database_and_a_removed_item_takes_its_links()
    {
        await using var w = await StartAsync();                  // an empty database: every migration ran at the start
        var k = w.Kit;
        Assert.Equal(0L, await CountAsync(k, "select count(*) from label"));
        // seeded: items and areas exist, the label tables are not there yet, then the script runs over them
        var sql = await new StreamReader(typeof(Todo.TodoHost).Assembly.GetManifestResourceStream("migrations/todo/011_labels.sql")!).ReadToEndAsync();
        await k.SqlAsync("drop table item_label; drop table label");
        var item = await ItemAsync(k, w.Anna.Id, "Seeded item");
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Seeded area')", Guid.CreateVersion7());
        await k.SqlAsync(sql);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where id = $1", item));
        var label = await LabelAsync(k, null, "Errands");
        await k.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2)", item, label);
        await k.SqlAsync("delete from item where id = $1", item);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_label"));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from label"));
        await k.SqlAsync("delete from label");
    }
}
