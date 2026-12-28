using System.Net;

namespace Todo.Tests;

/// <summary>
/// Who sees and changes what (DATA-03, TEST-01; docs/ARCHITECTURE.md section 2), against a real PostgreSQL: a private item is its owner's alone, in both directions and also for the
/// administrator; a household item is everyone's; a guessed id changes nothing on every write; the completion id the page makes; the version guard; the trash and its window.
/// </summary>
public class OwnerTests
{
    private sealed record World(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();
    }

    /// <summary>Anna is the administrator, Ben a member.</summary>
    private static async Task<World> StartAsync()
    {
        var kit = await AppKit.StartAsync();
        return new World(kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"));
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title = "Clean the bathroom", Guid? area = null)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, area_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, $3, $4, 'after', 7, 'day', current_date)", id, owner, area, title);
        return id;
    }

    private static async Task<Guid> CompletionAsync(AppKit kit, Guid item, Guid by)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date - 1, now() - interval '1 day', 'tap')", id, item, by);
        return id;
    }

    private static async Task<long> CountAsync(AppKit kit, string sql, params object?[] args) => (long)(await kit.SqlAsync(sql, args))!;

    private static (string, string)[] Tick(Guid cid, string? on = null) => on is null ? [("cid", cid.ToString()), ("next", "/")] : [("cid", cid.ToString()), ("on", on), ("next", "/")];

    private static (string, string)[] Form(string title, string whose = "mine", int version = 1, Guid? area = null) =>
        [("title", title), ("whose", whose), ("comes", "after"), ("n", "7"), ("unit", "day"), ("area", area?.ToString() ?? ""), ("version", version.ToString())];

    [Fact]
    public async Task Another_person_reaches_nothing_of_a_private_item_on_every_read_and_write()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Anna.Id);
        var done = await CompletionAsync(k, item, w.Anna.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{item}/window", w.Ben.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{item}/edit", w.Ben.Token))).StatusCode);
        Assert.DoesNotContain("Clean the bathroom", await (await k.Client.SendAsync(k.Get("/", w.Ben.Token))).Content.ReadAsStringAsync());
        Assert.DoesNotContain("Clean the bathroom", await (await k.Client.SendAsync(k.Get("/items", w.Ben.Token))).Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/done", w.Ben.Token, Tick(Guid.CreateVersion7()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/done", w.Ben.Token, Tick(Guid.CreateVersion7(), DateTime.UtcNow.AddDays(-3).ToString("yyyy-MM-dd")))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Mine now"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/delete", w.Ben.Token, ("version", "1"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/completions/{done}/remove", w.Ben.Token, ("next", "/"))).StatusCode);

        Assert.Equal("Clean the bathroom", await k.SqlAsync("select title from item where id = $1", item));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1", item));
        Assert.Equal(1, await k.SqlAsync("select version from item where id = $1", item));
    }

    [Fact]
    public async Task An_admin_sees_no_private_item_of_another_person()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bens = await ItemAsync(k, w.Ben.Id, "Feed the fish");
        var done = await CompletionAsync(k, bens, w.Ben.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{bens}/window", w.Anna.Token))).StatusCode);
        Assert.DoesNotContain("Feed the fish", await (await k.Client.SendAsync(k.Get("/items", w.Anna.Token))).Content.ReadAsStringAsync());
        Assert.DoesNotContain("Feed the fish", await (await k.Client.SendAsync(k.Get("/", w.Anna.Token))).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{bens}/done", w.Anna.Token, Tick(Guid.CreateVersion7()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/completions/{done}/remove", w.Anna.Token, ("next", "/"))).StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1", bens));
    }

    [Fact]
    public async Task A_household_item_is_everyones_and_any_adult_may_make_it_private()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null, "Water the plants");
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/window", w.Ben.Token))).StatusCode);
        var tick = await k.PostAsync($"/items/{item}/done", w.Ben.Token, Tick(Guid.CreateVersion7()));
        Assert.Equal(HttpStatusCode.SeeOther, tick.StatusCode);
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select done_by from completion where item_id = $1", item));

        // Ben makes it private: it is his, and Anna does not see it any more; she cannot make it the household's again
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Water the plants", "mine", 2))).StatusCode);
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where id = $1", item));
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{item}/window", w.Anna.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/edit", w.Anna.Token, Form("Water the plants", "household", 3))).StatusCode);
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where id = $1", item));
    }

    [Fact]
    public async Task A_member_who_did_not_make_a_household_item_may_delete_it_with_its_history()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null);
        await k.SqlAsync("update item set created_by = $1 where id = $2", w.Anna.Id, item);
        await CompletionAsync(k, item, w.Anna.Id);
        await CompletionAsync(k, item, w.Ben.Id);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/delete", w.Ben.Token, ("version", "1"))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where deleted_at is null"));
        Assert.Equal(2L, await CountAsync(k, "select count(*) from completion"));           // in the bin with its history, for 30 days
    }

    [Fact]
    public async Task A_member_cannot_make_another_persons_private_item_the_households()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var annas = await ItemAsync(k, w.Anna.Id, "Call the tax office");
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{annas}/edit", w.Ben.Token, Form("Call the tax office", "household", 1))).StatusCode);
        Assert.Equal(w.Anna.Id, await k.SqlAsync("select owner_id from item where id = $1", annas));
        // its owner may
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{annas}/edit", w.Anna.Token, Form("Call the tax office", "household", 1))).StatusCode);
        Assert.IsType<DBNull>(await k.SqlAsync("select owner_id from item where id = $1", annas));
    }

    [Fact]
    public async Task An_item_never_takes_an_area_of_another_person_and_a_household_item_no_private_area()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bensArea = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Garden')", bensArea, w.Ben.Id);
        var annasArea = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Papers')", annasArea, w.Anna.Id);

        var foreign = await k.PostAsync("/items/new", w.Anna.Token, Form("Mow the lawn", "mine", 0, bensArea));
        Assert.NotEqual(HttpStatusCode.SeeOther, foreign.StatusCode);
        var shared = await k.PostAsync("/items/new", w.Anna.Token, Form("Mow the lawn", "household", 0, annasArea));
        Assert.NotEqual(HttpStatusCode.SeeOther, shared.StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item"));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/items/new", w.Anna.Token, Form("Mow the lawn", "mine", 0, annasArea))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/settings/areas/{bensArea}/delete", w.Anna.Token)).StatusCode);
        // the edit page of an area (a tap on its row) is as closed as the remove
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/settings/areas/{bensArea}", w.Anna.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/settings/areas/{bensArea}", w.Anna.Token, ("name", "Mine now"), ("icon", "home"))).StatusCode);
        Assert.Equal(2L, await CountAsync(k, "select count(*) from area"));
    }

    [Fact]
    public async Task The_id_of_the_page_makes_one_completion_and_is_never_taken_from_another_item()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null);
        var other = await ItemAsync(k, null, "Water the plants");
        var cid = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/done", w.Anna.Token, Tick(cid))).StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/done", w.Anna.Token, Tick(cid))).StatusCode);    // the same post again
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where id = $1", cid));
        // the same id on another item, or by another person on the same item: refused, and nothing changes
        Assert.Equal(HttpStatusCode.BadRequest, (await k.PostAsync($"/items/{other}/done", w.Anna.Token, Tick(cid))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await k.PostAsync($"/items/{item}/done", w.Ben.Token, Tick(cid))).StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion"));
        Assert.Equal(item, await k.SqlAsync("select item_id from completion where id = $1", cid));
    }

    [Fact]
    // a refused edit or delete is the error page (409); nothing changes
    public async Task Edit_and_delete_of_an_older_version_are_refused()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/done", w.Ben.Token, Tick(Guid.CreateVersion7()))).StatusCode);   // version 2 now
        Assert.Equal(HttpStatusCode.Conflict, (await k.PostAsync($"/items/{item}/edit", w.Anna.Token, Form("Clean the bath", "household", 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await k.PostAsync($"/items/{item}/delete", w.Anna.Token, ("version", "1"))).StatusCode);
        Assert.Equal("Clean the bathroom", await k.SqlAsync("select title from item where id = $1", item));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/delete", w.Anna.Token, ("version", "2"))).StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion"));                                                             // the history waits in the bin with it
    }

    [Fact]
    public async Task A_removed_completion_comes_back_only_for_who_removed_it_and_only_within_ten_minutes()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null);
        var done = await CompletionAsync(k, item, w.Ben.Id);
        var before = await k.SqlAsync("select done_at::text || done_on::text || coalesce(due_on::text, '') || source from completion where id = $1", done);

        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/completions/{done}/remove", w.Anna.Token, ("next", "/"))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/completions/{done}/restore", w.Ben.Token, ("next", "/"))).StatusCode);   // Ben did not remove it
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/completions/{done}/restore", w.Anna.Token, ("next", "/"))).StatusCode);
        Assert.Equal(before, await k.SqlAsync("select done_at::text || done_on::text || coalesce(due_on::text, '') || source from completion where id = $1", done));
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select done_by from completion where id = $1", done));                                    // who did it stays

        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/completions/{done}/remove", w.Anna.Token, ("next", "/"))).StatusCode);
        await k.SqlAsync("update completion_trash set removed_at = removed_at - interval '11 minutes'");
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/completions/{done}/restore", w.Anna.Token, ("next", "/"))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));
    }

    [Fact]
    public async Task A_one_off_task_is_done_when_ticked_and_open_again_when_taken_back()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var task = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, null, 'Call the tax office', current_date)", task);
        var cid = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{task}/done", w.Anna.Token, Tick(cid))).StatusCode);
        Assert.Equal("done", await k.SqlAsync("select state from item where id = $1", task));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/completions/{cid}/remove", w.Anna.Token, ("next", "/"))).StatusCode);
        Assert.Equal("open", await k.SqlAsync("select state from item where id = $1", task));
    }

    [Fact]
    public async Task Deleting_the_person_who_did_it_keeps_the_history()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, null);
        await CompletionAsync(k, item, w.Ben.Id);
        await k.SqlAsync("delete from users where id = $1", w.Ben.Id);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1 and done_by is null", item));
    }
}
