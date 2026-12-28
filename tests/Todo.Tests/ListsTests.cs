using System.Net;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Services;

namespace Todo.Tests;

/// <summary>
/// Checklists and projects (milestone 3, docs/ARCHITECTURE.md sections 2, 3 and 6), against a real PostgreSQL and through the pages: a line or a step is seen exactly by who sees its PARENT (a guessed id of
/// another person's private item is 404 for every read and write, a person it is shared with may do all of it); a line's tick is its state and writes no completion; a done chore opens its lines again;
/// Today shows a project's next open step by position; quick capture makes the item its line names.
/// </summary>
public class ListsTests
{
    private sealed record World(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben, (Guid Id, string Token) Cleo) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();
    }

    /// <summary>Anna is the administrator, Ben and Cleo are members.</summary>
    private static async Task<World> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return new World(kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"), await kit.AddPersonAsync("cleo", "member"));
    }

    /// <summary>A one-off item that holds something, with its children (open, in this order, positions 1, 2, 3 …).</summary>
    private static async Task<(Guid Parent, Guid[] Children)> HolderAsync(AppKit kit, Guid? owner, string holds, string title, params string[] children)
    {
        var parent = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, holds, due_on) values ($1, $2, $3, $4, current_date)", parent, owner, title, holds);
        var ids = new Guid[children.Length];
        for (var k = 0; k < ids.Length; k++)
        {
            ids[k] = Guid.CreateVersion7();
            await kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, $4, $5)", ids[k], owner, parent, children[k], k + 1);
        }
        return (parent, ids);
    }

    private static async Task<string> StateAsync(AppKit kit, Guid item) => (string)(await kit.SqlAsync("select state from item where id = $1", item))!;

    private static async Task<long> CountAsync(AppKit kit, string sql, params object?[] args) => (long)(await kit.SqlAsync(sql, args))!;

    private static Task<HttpResponseMessage> LineAsync(World w, string token, Guid parent, string what, Guid? line = null, string? title = null) =>
        w.Kit.PostAsync($"/items/{parent}/lines", token, [("do", what), ("line", (line ?? Guid.Empty).ToString()), ("title", title ?? ""), ("next", $"/items/{parent}")]);

    private static async Task<string> PageAsync(World w, string path, string token)
    {
        var response = await w.Kit.Client.SendAsync(w.Kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Another_person_reaches_no_line_or_step_of_a_private_item_by_a_guessed_id()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (list, lines) = await HolderAsync(k, w.Ben.Id, "checklist", "Pack the bag", "Socks", "Charger");
        var (project, steps) = await HolderAsync(k, w.Ben.Id, "project", "Paint the shed", "Sand", "Prime", "Paint");

        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{list}/window", w.Anna.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{lines[0]}/window", w.Anna.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{steps[1]}/window", w.Anna.Token))).StatusCode);
        Assert.DoesNotContain("Prime", await PageAsync(w, "/", w.Anna.Token));
        Assert.DoesNotContain("Socks", await PageAsync(w, "/", w.Anna.Token));

        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Anna.Token, list, "tick", lines[0])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Anna.Token, list, "add", title: "Hat")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Anna.Token, list, "delete", lines[1])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Anna.Token, project, "down", steps[0])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Anna.Token, project, "delete", steps[0])).StatusCode);
        // the parent's id in the address changes nothing: the line is looked up through its own parent
        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Anna.Token, Guid.CreateVersion7(), "tick", lines[0])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{steps[0]}/done", w.Anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);

        Assert.Equal("open", await StateAsync(k, lines[0]));
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item where parent_id = $1", list));
        Assert.Equal(3L, await CountAsync(k, "select count(*) from item where parent_id = $1", project));
        Assert.Equal(1, await k.SqlAsync("select position from item where id = $1", steps[0]));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));
    }

    [Fact]
    public async Task A_person_the_item_is_shared_with_sees_ticks_adds_moves_and_removes_its_lines()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (list, lines) = await HolderAsync(k, w.Ben.Id, "checklist", "Pack the bag", "Socks", "Charger");
        var (project, steps) = await HolderAsync(k, w.Ben.Id, "project", "Paint the shed", "Sand", "Prime", "Paint");
        await k.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", list, w.Cleo.Id);
        await k.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", project, w.Cleo.Id);

        var page = await PageAsync(w, $"/items/{list}/window", w.Cleo.Token);
        Assert.Contains("Socks", page);
        Assert.Contains("Charger", page);
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{steps[0]}/window", w.Cleo.Token))).StatusCode);

        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Cleo.Token, list, "tick", lines[0])).StatusCode);
        Assert.Equal("done", await StateAsync(k, lines[0]));
        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Cleo.Token, list, "untick", lines[0])).StatusCode);
        Assert.Equal("open", await StateAsync(k, lines[0]));

        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Cleo.Token, list, "add", title: "Hat")).StatusCode);
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where parent_id = $1 and title = 'Hat'", list));          // a child has its parent's owner
        Assert.Equal(3, await k.SqlAsync("select position from item where parent_id = $1 and title = 'Hat'", list));

        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Cleo.Token, project, "down", steps[0])).StatusCode);
        Assert.Equal(2, await k.SqlAsync("select position from item where id = $1", steps[0]));
        Assert.Equal(1, await k.SqlAsync("select position from item where id = $1", steps[1]));
        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Cleo.Token, project, "up", steps[2])).StatusCode);
        Assert.Equal(2, await k.SqlAsync("select position from item where id = $1", steps[2]));
        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Cleo.Token, project, "up", steps[1])).StatusCode);          // first already: nothing happens
        Assert.Equal(1, await k.SqlAsync("select position from item where id = $1", steps[1]));

        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{steps[1]}/done", w.Cleo.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);
        Assert.Equal(w.Cleo.Id, await k.SqlAsync("select done_by from completion where item_id = $1", steps[1]));
        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Cleo.Token, list, "delete", lines[1])).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where id = $1 and deleted_at is null", lines[1]));        // into the bin, with Undo
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{list}/delete", w.Ben.Token, ("version", "1"))).StatusCode);         // the owner deletes: into the bin, and the children are not seen without it
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where id = $1 and deleted_at is null", list));
        Assert.Equal(404, (int)(await k.Client.SendAsync(k.Get($"/items/{lines[0]}/window", w.Ben.Token))).StatusCode);
    }

    [Fact]
    public async Task A_line_is_ticked_by_its_state_without_a_completion_and_the_parents_tick_is_the_completion()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (list, lines) = await HolderAsync(k, null, "checklist", "Pack the bag", "Socks");
        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Ben.Token, list, "tick", lines[0])).StatusCode);
        Assert.Equal("done", await StateAsync(k, lines[0]));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));
        Assert.Equal("open", await StateAsync(k, list));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{list}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1", list));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion where item_id = $1", lines[0]));
        Assert.Equal("done", await StateAsync(k, list));
        // a step of a project is no line: ticking it as a line is refused
        var (project, steps) = await HolderAsync(k, null, "project", "Paint the shed", "Sand");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await LineAsync(w, w.Ben.Token, project, "tick", steps[0])).StatusCode);
        Assert.Equal("open", await StateAsync(k, steps[0]));
    }

    [Fact]
    public async Task A_chore_that_is_done_opens_its_lines_again()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var chore = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, holds, rule_kind, rule_n, rule_unit, starts_on) values ($1, null, 'Weekly shop', 'checklist', 'after', 7, 'day', current_date)", chore);
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, parent_id, title, position, state) values ($1, null, $2, 'Milk', 1, 'done')", a, chore);
        await k.SqlAsync("insert into item (id, owner_id, parent_id, title, position, state) values ($1, null, $2, 'Bread', 2, 'open')", b, chore);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{chore}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);
        Assert.Equal("open", await StateAsync(k, a));
        Assert.Equal("open", await StateAsync(k, b));
        Assert.Equal("open", await StateAsync(k, chore));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion where item_id <> $1", chore));
    }

    [Fact]
    public async Task A_checklist_has_the_ring_in_a_list_and_its_tick_is_taken_back_and_bulk_ticked_like_any_task()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (list, _) = await HolderAsync(k, w.Ben.Id, "checklist", "Pack the bag", "Socks");
        var (project, _) = await HolderAsync(k, w.Ben.Id, "project", "Paint the shed", "Sand");
        var page = await PageAsync(w, "/", w.Ben.Token);
        Assert.Contains($"action=\"/items/{list}/done\"", page);
        Assert.DoesNotContain($"action=\"/items/{project}/done\"", page);

        var cid = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{list}/done", w.Ben.Token, ("cid", cid.ToString()), ("next", "/items"))).StatusCode);
        Assert.Equal("done", await StateAsync(k, list));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/completions/{cid}/remove", w.Ben.Token, ("next", "/items"))).StatusCode);
        Assert.Equal("open", await StateAsync(k, list));

        await using var scope = k.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(w.Ben.Token, default);
        var done = await rs.Run(scope.ServiceProvider.GetRequiredService<CompleteItems>(), new BulkInput([list]), default);
        Assert.Equal((1, 0), (done.Value.Changed, done.Value.Skipped));
        Assert.Equal("done", await StateAsync(k, list));
    }

    [Fact]
    public async Task Today_shows_the_next_open_step_of_a_project_by_position_and_not_the_project()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (project, steps) = await HolderAsync(k, w.Ben.Id, "project", "Paint the shed", "Sand the walls", "Prime the walls", "Paint the walls");
        var today = await PageAsync(w, "/", w.Ben.Token);
        Assert.Contains("Sand the walls", today);
        Assert.DoesNotContain("Prime the walls", today);
        Assert.Contains("Schritt 1 von 3", today);
        Assert.DoesNotContain($"/items/{project}/done", today);
        Assert.Contains($"/items/{steps[0]}/done", today);

        await k.PostAsync($"/items/{steps[0]}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        today = await PageAsync(w, "/", w.Ben.Token);
        Assert.Contains("Prime the walls", today);
        Assert.DoesNotContain("Paint the walls", today);

        // an order changed by hand: the first open step by position follows
        await LineAsync(w, w.Ben.Token, project, "up", steps[2]);
        Assert.Contains("Paint the walls", await PageAsync(w, "/", w.Ben.Token));

        await k.PostAsync($"/items/{steps[2]}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        Assert.Equal("open", await StateAsync(k, project));
        await k.PostAsync($"/items/{steps[1]}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        Assert.Equal("done", await StateAsync(k, project));          // the last step done: the project is done
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion where item_id = $1", project));
        Assert.DoesNotContain("Paint the shed", await PageAsync(w, "/", w.Ben.Token));

        // taking a step back opens the project again
        var cid = await k.SqlAsync("select id from completion where item_id = $1", steps[1]);
        await k.PostAsync($"/completions/{cid}/remove", w.Ben.Token, ("next", "/"));
        Assert.Equal("open", await StateAsync(k, project));
        Assert.Contains("Prime the walls", await PageAsync(w, "/", w.Ben.Token));
    }

    [Fact]
    public async Task A_project_with_its_item_form_and_an_item_that_still_holds_lines_keeps_the_rules()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        (string, string)[] Form(string holds, string comes = "once", int version = 1) =>
            [("title", "Trip"), ("whose", "mine"), ("comes", comes), ("n", "7"), ("unit", "day"), ("area", ""), ("version", version.ToString()), ("holds", holds)];
        var made = await k.PostAsync("/items/new", w.Ben.Token, Form("project").Where(f => f.Item1 != "version").ToArray());
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        var id = (Guid)(await k.SqlAsync("select id from item where title = 'Trip'"))!;
        Assert.Equal("project", await k.SqlAsync("select holds from item where id = $1", id));
        // a chore is no project, but may hold a checklist
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await k.PostAsync($"/items/{id}/edit", w.Ben.Token, Form("project", "after"))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{id}/edit", w.Ben.Token, Form("checklist", "after"))).StatusCode);
        Assert.Equal("checklist", await k.SqlAsync("select holds from item where id = $1", id));
        await LineAsync(w, w.Ben.Token, id, "add", title: "Passport");
        var version = (int)(await k.SqlAsync("select version from item where id = $1", id))!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await k.PostAsync($"/items/{id}/edit", w.Ben.Token, Form("none", "after", version))).StatusCode);
        Assert.Equal("checklist", await k.SqlAsync("select holds from item where id = $1", id));
    }

    [Fact]
    public async Task The_first_line_makes_an_item_a_checklist_and_it_stays_one_when_the_last_line_goes()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var plain = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Plain', current_date)", plain, w.Ben.Id);
        var chore = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, null, 'Bins', 'every', 1, 'week', current_date)", chore);

        // another person's private item: nothing changes
        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Anna.Token, plain, "add", title: "x")).StatusCode);
        Assert.IsType<DBNull>(await k.SqlAsync("select holds from item where id = $1", plain));
        foreach (var id in new[] { plain, chore })
        {
            Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Ben.Token, id, "add", title: "First")).StatusCode);
            Assert.Equal("checklist", await k.SqlAsync("select holds from item where id = $1", id));
            Assert.Equal(2, await k.SqlAsync("select version from item where id = $1", id));
            Assert.Equal(1L, await CountAsync(k, "select count(*) from item where parent_id = $1", id));
        }
        var line = (Guid)(await k.SqlAsync("select id from item where parent_id = $1", plain))!;
        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Ben.Token, plain, "delete", line)).StatusCode);
        Assert.Equal("checklist", await k.SqlAsync("select holds from item where id = $1", plain));
        // a step of a project takes no line, as before
        var (_, steps) = await HolderAsync(k, w.Ben.Id, "project", "Shed", "Sand");
        Assert.Equal(HttpStatusCode.NotFound, (await LineAsync(w, w.Ben.Token, steps[0], "add", title: "x")).StatusCode);
        Assert.IsType<DBNull>(await k.SqlAsync("select holds from item where id = $1", steps[0]));
    }

    [Fact]
    public async Task A_line_of_an_item_in_an_area_has_no_area_so_it_is_never_sent_to_google()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var area = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Home')", area, w.Ben.Id);
        var (list, _) = await HolderAsync(k, w.Ben.Id, "checklist", "Pack the bag");
        await k.SqlAsync("update item set area_id = $2 where id = $1", list, area);
        await LineAsync(w, w.Ben.Token, list, "add", title: "Hat");
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where parent_id = $1 and area_id is null and owner_id = $2", list, w.Ben.Id));
    }

    [Fact]
    public async Task Quick_capture_makes_the_item_its_line_names()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var home = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Home')", home);
        var mine = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Garden')", mine, w.Ben.Id);

        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Call the plumber #home @Cleo 2027-01-15"), ("next", "/"))).StatusCode);
        Assert.Equal("Call the plumber", await k.SqlAsync("select title from item where title like 'Call%'"));
        Assert.Equal(home, await k.SqlAsync("select area_id from item where title like 'Call%'"));
        Assert.Equal(w.Cleo.Id, await k.SqlAsync("select assignee_id from item where title like 'Call%'"));
        Assert.Equal(DBNull.Value, await k.SqlAsync("select owner_id from item where title like 'Call%'"));          // given to a person: the household's
        Assert.Equal(new DateOnly(2027, 1, 15), DateOnly.FromDateTime((DateTime)(await k.SqlAsync("select due_on::timestamp from item where title like 'Call%'"))!));

        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Water the plants #GARDEN #nowhere"), ("next", "/items"))).StatusCode);
        Assert.Equal(mine, await k.SqlAsync("select area_id from item where title = 'Water the plants #nowhere'"));
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where title = 'Water the plants #nowhere'"));          // without @ it is private

        // a time and a repeat: a chore with that rule and that time; a time alone is a task due today at that time
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Bins #garden jeden Mo und Do um 18:30"), ("next", "/"))).StatusCode);
        Assert.Equal("weekdays", await k.SqlAsync("select rule_kind from item where title = 'Bins'"));
        Assert.Equal((short)9, await k.SqlAsync("select rule_days from item where title = 'Bins'"));
        Assert.Equal(new TimeOnly(18, 30), (TimeOnly)(await k.SqlAsync("select due_time from item where title = 'Bins'"))!);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Pay rent alle 3 Tage"), ("next", "/"))).StatusCode);
        Assert.Equal("every", await k.SqlAsync("select rule_kind from item where title = 'Pay rent'"));
        Assert.Equal((short)3, await k.SqlAsync("select rule_n from item where title = 'Pay rent'"));
        Assert.Equal(DBNull.Value, await k.SqlAsync("select due_time from item where title = 'Pay rent'"));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "Call mum 6pm"), ("next", "/"))).StatusCode);
        Assert.Equal(DBNull.Value, await k.SqlAsync("select rule_kind from item where title = 'Call mum'"));
        Assert.Equal(new TimeOnly(18, 0), (TimeOnly)(await k.SqlAsync("select due_time from item where title = 'Call mum'"))!);
        Assert.NotEqual(DBNull.Value, await k.SqlAsync("select due_on from item where title = 'Call mum'"));

        var before = await CountAsync(k, "select count(*) from item");
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Ben.Token, ("text", "  #home "), ("next", "/"))).StatusCode);          // no title: nothing is made
        Assert.Equal(before, await CountAsync(k, "select count(*) from item"));
        // another person's private area is no area to name
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/capture", w.Cleo.Token, ("text", "Mow #garden"), ("next", "/"))).StatusCode);
        Assert.Equal(DBNull.Value, await k.SqlAsync("select area_id from item where title = 'Mow #garden'"));
    }

    [Fact]
    public async Task A_child_is_changed_only_through_the_line_services()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (list, lines) = await HolderAsync(k, w.Ben.Id, "checklist", "Pack the bag", "Socks");
        (string, string)[] Form() => [("title", "Renamed"), ("whose", "mine"), ("comes", "once"), ("n", "7"), ("unit", "day"), ("area", ""), ("version", "1"), ("holds", "project")];
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{lines[0]}/edit", w.Ben.Token, Form())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{lines[0]}/delete", w.Ben.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{lines[0]}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);
        Assert.Equal("Socks", await k.SqlAsync("select title from item where id = $1", lines[0]));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where id = $1", lines[0]));
    }

    [Fact]
    public async Task A_parent_without_holds_that_has_children_becomes_a_checklist_when_saved_and_a_backdated_tick_leaves_the_lines()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (list, lines) = await HolderAsync(k, w.Ben.Id, "checklist", "Imported", "Sub");
        await k.SqlAsync("update item set holds = null where id = $1", list);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{list}/edit", w.Ben.Token,
            [("title", "Imported"), ("whose", "mine"), ("comes", "once"), ("n", "7"), ("unit", "day"), ("area", ""), ("version", "1"), ("holds", "none")])).StatusCode);
        Assert.Equal("checklist", await k.SqlAsync("select holds from item where id = $1", list));

        var chore = Guid.CreateVersion7();
        var line = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, holds, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, 'Weekly shop', 'checklist', 'after', 7, 'day', current_date - 30)", chore, w.Ben.Id);
        await k.SqlAsync("insert into item (id, owner_id, parent_id, title, position, state) values ($1, $2, $3, 'Milk', 1, 'done')", line, w.Ben.Id, chore);
        await k.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date, now(), 'tap')", Guid.CreateVersion7(), chore, w.Ben.Id);
        var back = DateTime.UtcNow.AddDays(-5).ToString("yyyy-MM-dd");
        await k.PostAsync($"/items/{chore}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("on", back), ("next", "/"));
        Assert.Equal("done", await StateAsync(k, line));          // entered for a day before the newest: the lines stay as they are
    }

    [Fact]
    public async Task A_project_closed_by_hand_stays_closed_when_a_step_changes_and_opens_when_one_is_added()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (project, steps) = await HolderAsync(k, w.Ben.Id, "project", "Paint the shed", "Sand", "Prime");
        await k.PostAsync($"/items/{project}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        Assert.Equal("done", await StateAsync(k, project));
        await k.PostAsync($"/items/{steps[0]}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        Assert.Equal("done", await StateAsync(k, project));
        var version = await k.SqlAsync("select version from item where id = $1", project);
        await k.PostAsync($"/items/{steps[1]}/done", w.Ben.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        Assert.Equal(version, await k.SqlAsync("select version from item where id = $1", project));          // a state change by the steps does not bump the form's version
        await LineAsync(w, w.Ben.Token, project, "add", title: "Clean the brushes");
        Assert.Equal("open", await StateAsync(k, project));
    }

    [Fact]
    public async Task A_new_line_lands_at_the_end_even_when_the_others_have_no_position()
    {
        await using var w = await StartAsync();
        var (parent, kids) = await HolderAsync(w.Kit, null, "checklist", "Trip", "Hut", "Zelt");
        await w.Kit.SqlAsync("update item set position = null where parent_id = $1", parent);
        Assert.Equal(HttpStatusCode.SeeOther, (await LineAsync(w, w.Anna.Token, parent, "add", title: "Sonnencreme")).StatusCode);
        var order = await w.Kit.SqlAsync("select string_agg(title, ',' order by position nulls last, lower(title), id) from item where parent_id = $1", parent);
        Assert.Equal("Hut,Zelt,Sonnencreme", (string)order!);
    }

    [Fact]
    public async Task A_deleted_step_goes_to_the_bin_with_undo_and_the_project_follows_what_is_left()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (project, steps) = await HolderAsync(k, w.Ben.Id, "project", "Paint the shed", "Sand", "Prime");
        await k.SqlAsync("update item set state = 'done' where id = $1", steps[0]);

        var deleted = await LineAsync(w, w.Ben.Token, project, "delete", steps[1]);
        Assert.Equal(HttpStatusCode.SeeOther, deleted.StatusCode);
        var cookies = Uri.UnescapeDataString(string.Join(";", deleted.Headers.TryGetValues("Set-Cookie", out var v) ? v : []));
        Assert.Contains("hint.deleted|", cookies);                                   // the same toast as an item
        Assert.Contains("/items/restore", cookies);                                   // with Undo
        Assert.IsType<DateTime>(await k.SqlAsync("select deleted_at from item where id = $1", steps[1]));      // the row stays
        Assert.DoesNotContain("Prime", await PageAsync(w, $"/items/{project}/window", w.Ben.Token));
        Assert.Equal("done", await StateAsync(k, project));                           // only the done step is left

        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/restore?id={steps[1]}", w.Cleo.Token)).StatusCode);      // not Cleo's to see
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/restore?id={steps[1]}", w.Ben.Token)).StatusCode);
        Assert.Contains("Prime", await PageAsync(w, $"/items/{project}/window", w.Ben.Token));
        Assert.Equal("open", await StateAsync(k, project));
    }

    [Fact]
    public async Task The_delete_of_a_step_s_own_page_is_the_project_s_line_delete_and_puts_the_step_in_the_bin()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (project, steps) = await HolderAsync(k, w.Ben.Id, "project", "Paint the shed", "Sand", "Prime");
        var page = await PageAsync(w, $"/items/{steps[1]}/window", w.Ben.Token);
        Assert.Contains($"action=\"/items/{project}/lines\"", page);                      // not the item delete, which answers 404 for a child
        Assert.DoesNotContain($"action=\"/items/{steps[1]}/delete\"", page);

        var deleted = await LineAsync(w, w.Ben.Token, project, "delete", steps[1]);
        Assert.Equal(HttpStatusCode.SeeOther, deleted.StatusCode);
        Assert.IsType<DateTime>(await k.SqlAsync("select deleted_at from item where id = $1", steps[1]));
    }
}
