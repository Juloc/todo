using System.Net;
using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Data;
using Todo.Services;

namespace Todo.Tests;

/// <summary>
/// The family (milestone 2, docs/ARCHITECTURE.md sections 2 and 3), against a real PostgreSQL and through the pages: a private item shared with a person is read, ticked and edited by that person and by
/// nobody else (not by another member, not by the administrator), in both directions and after unsharing; only its owner deletes it or changes its sharing; an item is given only to a person who may have it;
/// a rotating chore stands on the day of whoever did it least and is not away; away is any adult's to set.
/// </summary>
public class FamilyTests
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

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title = "Clean the bathroom", bool chore = true)
    {
        var id = Guid.CreateVersion7();
        if (chore) await kit.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, $3, 'after', 7, 'day', current_date)", id, owner, title);
        else await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date)", id, owner, title);
        return id;
    }

    private static Task ShareAsync(AppKit kit, Guid item, Guid person) => kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", item, person);

    private static async Task<int> VersionAsync(AppKit kit, Guid item) => (int)(await kit.SqlAsync("select version from item where id = $1", item))!;

    private static async Task<long> CountAsync(AppKit kit, string sql, params object?[] args) => (long)(await kit.SqlAsync(sql, args))!;

    private static (string, string)[] Tick(Guid cid) => [("cid", cid.ToString()), ("next", "/")];

    /// <summary>The item form as the page posts it: title, whose, the rhythm, the version, and the "Who" fields (shared with, given to, takes turns).</summary>
    private static (string, string)[] Form(string title, string whose = "mine", int version = 1, Guid[]? share = null, Guid? assignee = null, Guid[]? rota = null, string comes = "after")
    {
        var fields = new List<(string, string)> { ("title", title), ("whose", whose), ("comes", comes), ("n", "7"), ("unit", "day"), ("area", ""), ("version", version.ToString()), ("assignee", assignee?.ToString() ?? "") };
        if (share is not null) fields.Add(("shared", "1"));       // the list was on the form: an empty list means nobody
        foreach (var s in share ?? []) fields.Add(("share", s.ToString()));
        foreach (var r in rota ?? []) fields.Add(("rota", r.ToString()));
        return [.. fields];
    }

    /// <summary>A service as a person, the way a page would call it.</summary>
    private static async Task<Result<TOut>> RunAsync<TIn, TOut, TService>(World w, string token, TIn input) where TService : Service<TIn, TOut>
    {
        await using var scope = w.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        return await rs.Run(scope.ServiceProvider.GetRequiredService<TService>(), input, default);
    }

    private static async Task<string> PageAsync(World w, string path, string token)
    {
        var response = await w.Kit.Client.SendAsync(w.Kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task A_person_who_is_given_an_item_and_shared_with_stands_once_under_people()
    {
        await using var w = await StartAsync();
        var item = await ItemAsync(w.Kit, w.Anna.Id, "Given and shared", chore: false);
        await ShareAsync(w.Kit, item, w.Ben.Id);
        await w.Kit.SqlAsync("update item set assignee_id = $2 where id = $1", item, w.Ben.Id);
        var page = await PageAsync(w, $"/items/{item}/window", w.Anna.Token);
        Assert.Contains("Zugeteilt an · geteilt", page);
        Assert.DoesNotContain(">geteilt<", page);
    }

    [Fact]
    public async Task The_away_page_carries_the_name_of_its_place_as_its_heading()
    {
        await using var w = await StartAsync();
        var page = await PageAsync(w, "/settings/away", w.Anna.Token);
        Assert.Contains(">Abwesenheit</h1>", page);
    }

    [Fact]
    public async Task A_person_a_private_item_is_shared_with_reads_ticks_and_edits_it_and_the_owner_stays_the_owner()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        await ShareAsync(k, item, w.Cleo.Id);

        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/window", w.Cleo.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/edit", w.Cleo.Token))).StatusCode);
        Assert.Contains("Clean the bathroom", await PageAsync(w, "/", w.Cleo.Token));
        Assert.Contains("Clean the bathroom", await PageAsync(w, "/", w.Cleo.Token));

        var cid = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/done", w.Cleo.Token, Tick(cid))).StatusCode);
        Assert.Equal(w.Cleo.Id, await k.SqlAsync("select done_by from completion where id = $1", cid));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/edit", w.Cleo.Token, Form("Clean the bath", "mine", 2))).StatusCode);
        Assert.Equal("Clean the bath", await k.SqlAsync("select title from item where id = $1", item));
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where id = $1", item));          // an edit by the sharee never takes the item over
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/completions/{cid}/remove", w.Cleo.Token, ("next", "/"))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion where item_id = $1", item));
        // the shared person's own form cannot change the sharing or the area: a forged share field is ignored
        await k.PostAsync($"/items/{item}/edit", w.Cleo.Token, Form("Clean the bath", "mine", 4, share: [w.Anna.Id]));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item_share where item_id = $1", item));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_share where item_id = $1 and user_id = $2", item, w.Anna.Id));
    }

    [Fact]
    public async Task A_member_it_is_not_shared_with_and_the_administrator_get_not_found_for_every_read_and_write_by_a_guessed_id()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        await ShareAsync(k, item, w.Cleo.Id);
        var done = Guid.CreateVersion7();
        await k.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date - 1, now() - interval '1 day', 'tap')", done, item, w.Ben.Id);
        var stranger = await k.AddPersonAsync("dana", "member");

        foreach (var token in new[] { w.Anna.Token, stranger.Token })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{item}/window", token))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{item}/edit", token))).StatusCode);
            Assert.DoesNotContain("Clean the bathroom", await PageAsync(w, "/", token));
            Assert.DoesNotContain("Clean the bathroom", await PageAsync(w, "/", token));
            Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/done", token, Tick(Guid.CreateVersion7()))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/edit", token, Form("Mine now", "mine", 1, share: [w.Anna.Id], assignee: w.Anna.Id))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/edit", token, Form("Mine now", "household", 1))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/delete", token, ("version", "1"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/completions/{done}/remove", token, ("next", "/"))).StatusCode);
        }
        Assert.Equal("Clean the bathroom", await k.SqlAsync("select title from item where id = $1", item));
        Assert.Equal(1, await k.SqlAsync("select version from item where id = $1", item));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item_share where item_id = $1", item));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1", item));
    }

    [Fact]
    public async Task After_unsharing_the_person_gets_not_found_and_loses_the_item_as_assignee_and_from_its_rotation()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        await ShareAsync(k, item, w.Cleo.Id);
        await ShareAsync(k, item, w.Anna.Id);
        await k.SqlAsync("update item set assignee_id = $2 where id = $1", item, w.Cleo.Id);
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/window", w.Cleo.Token))).StatusCode);

        // Ben (the owner) takes Cleo off but still names her as assignee: refused, nothing saved; then takes her off and names nobody; Anna stays
        var refused = await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Clean the bathroom", "mine", 1, share: [w.Anna.Id], assignee: w.Cleo.Id));
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item_share where user_id = $1", w.Cleo.Id));
        var unshare = await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Clean the bathroom", "mine", 1, share: [w.Anna.Id]));
        Assert.Equal(HttpStatusCode.SeeOther, unshare.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.SendAsync(k.Get($"/items/{item}/window", w.Cleo.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/done", w.Cleo.Token, Tick(Guid.CreateVersion7()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/edit", w.Cleo.Token, Form("Taken", "mine", 3))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{item}/delete", w.Cleo.Token, ("version", "3"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/window", w.Anna.Token))).StatusCode);
        Assert.IsType<DBNull>(await k.SqlAsync("select assignee_id from item where id = $1", item));                   // she was the assignee: no more
        Assert.Equal("Clean the bathroom", await k.SqlAsync("select title from item where id = $1", item));
    }

    [Fact]
    public async Task Only_the_owner_deletes_a_shared_item_changes_its_sharing_or_makes_it_the_households()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        await ShareAsync(k, item, w.Cleo.Id);

        var delete = await k.PostAsync($"/items/{item}/delete", w.Cleo.Token, ("version", "1"));
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);                            // refused with 403, not "not found": the person sees the item, it is not theirs to delete
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where id = $1", item));
        var household = await k.PostAsync($"/items/{item}/edit", w.Cleo.Token, Form("Clean the bathroom", "household", 1));
        Assert.Equal(HttpStatusCode.Forbidden, household.StatusCode);
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where id = $1", item));
        // the page of a shared item offers no deletion to the shared person, and does to the owner
        Assert.DoesNotContain("form=\"win-delete\"", await PageAsync(w, $"/items/{item}/window", w.Cleo.Token));
        Assert.Contains("form=\"win-delete\"", await PageAsync(w, $"/items/{item}/window", w.Ben.Token));

        // the owner may: make it the household's (the shares go), and then delete it
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Clean the bathroom", "household", 1, share: [w.Cleo.Id]))).StatusCode);
        Assert.IsType<DBNull>(await k.SqlAsync("select owner_id from item where id = $1", item));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_share where item_id = $1", item));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/delete", w.Ben.Token, ("version", (await k.SqlAsync("select version from item where id = $1", item))!.ToString()!))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where id = $1 and deleted_at is null", item));         // in the bin, not live
    }

    [Fact]
    public async Task A_shared_person_saves_an_edit_from_the_dialog_that_has_no_whose_and_no_area()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        await ShareAsync(k, item, w.Cleo.Id);
        var area = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Ben only')", area, w.Ben.Id);
        await k.SqlAsync("update item set area_id = $2 where id = $1", item, area);
        // the dialog of a shared person leaves out "whose", the area and the sharing
        var posted = Form("Scrub the bathroom", "mine", 1).Where(f => f.Item1 is not ("whose" or "area")).ToArray();
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/edit", w.Cleo.Token, posted)).StatusCode);
        Assert.Equal("Scrub the bathroom", await k.SqlAsync("select title from item where id = $1", item));
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where id = $1", item));
        Assert.Equal(area, await k.SqlAsync("select area_id from item where id = $1", item));
        // the same absent field from the owner keeps a household item the household's
        var household = await ItemAsync(k, null, "Water the plants");
        var again = Form("Water the plants well", "household", 1).Where(f => f.Item1 is not ("whose" or "area")).ToArray();
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{household}/edit", w.Ben.Token, again)).StatusCode);
        Assert.IsType<DBNull>(await k.SqlAsync("select owner_id from item where id = $1", household));
    }

    [Fact]
    public async Task A_person_who_is_deactivated_or_loses_the_role_is_no_seat_no_share_and_no_assignee()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        await ShareAsync(k, item, w.Cleo.Id);
        await ShareAsync(k, item, w.Anna.Id);
        Assert.True((await RunAsync<AssignmentInput, None, SaveAssignment>(w, w.Ben.Token, new AssignmentInput(item, await VersionAsync(k, item), null, [w.Ben.Id, w.Cleo.Id, w.Anna.Id]))).Ok);
        var seen = (await RunAsync<Guid, ItemView, ReadItem>(w, w.Ben.Token, item)).Value;
        Assert.Equal(3, seen.Rota.Length);
        Assert.Equal(2, seen.Shared.Length);

        await k.SqlAsync("update users set state = 'blocked' where id = $1", w.Cleo.Id);            // deactivated
        await k.SqlAsync("update users set roles = array['viewer']::text[] where id = $1", w.Anna.Id);   // lost todo's role
        seen = (await RunAsync<Guid, ItemView, ReadItem>(w, w.Ben.Token, item)).Value;
        Assert.Equal([w.Ben.Id], seen.Rota.Select(r => r.User));
        Assert.Empty(seen.Shared);

        // an assignee who is not a person any more is nobody
        await k.SqlAsync("update users set state = 'active' where id = $1", w.Cleo.Id);
        await k.SqlAsync("delete from item_rotation where item_id = $1", item);
        await k.SqlAsync("update item set assignee_id = $2 where id = $1", item, w.Cleo.Id);
        Assert.Equal(w.Cleo.Id, (await RunAsync<Guid, ItemView, ReadItem>(w, w.Ben.Token, item)).Value.Item.AssigneeId);
        await k.SqlAsync("update users set state = 'blocked' where id = $1", w.Cleo.Id);
        Assert.Null((await RunAsync<Guid, ItemView, ReadItem>(w, w.Ben.Token, item)).Value.Item.AssigneeId);
    }

    [Fact]
    public async Task A_shared_person_does_not_see_the_name_of_the_owners_private_area()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        await ShareAsync(k, item, w.Cleo.Id);
        var area = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Ben only')", area, w.Ben.Id);
        await k.SqlAsync("update item set area_id = $2 where id = $1", item, area);
        Assert.Equal("Ben only", (await RunAsync<Guid, ItemView, ReadItem>(w, w.Ben.Token, item)).Value.Item.AreaName);
        var theirs = (await RunAsync<Guid, ItemView, ReadItem>(w, w.Cleo.Token, item)).Value;
        Assert.Null(theirs.Item.AreaName);
        Assert.Null(theirs.AreaId);
        var list = (await RunAsync<ItemsQuery, ItemList, ListItems>(w, w.Cleo.Token, new ItemsQuery())).Value;
        Assert.All(list.Items.Items, i => Assert.Null(i.AreaName));
    }

    [Fact]
    public async Task A_private_item_is_given_only_to_its_owner_or_a_person_it_is_shared_with()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        var refused = await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Clean the bathroom", "mine", 1, assignee: w.Cleo.Id));     // not shared with Cleo
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.StatusCode);
        Assert.IsType<DBNull>(await k.SqlAsync("select assignee_id from item where id = $1", item));
        Assert.Equal(1, await k.SqlAsync("select version from item where id = $1", item));                                                     // nothing was saved at all
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Clean the bathroom", "mine", 1, assignee: Guid.NewGuid()))).StatusCode);   // nobody
        var blocked = await k.AddPersonAsync("erin", "member");
        await k.SqlAsync("update users set state = 'blocked' where id = $1", blocked.Id);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Clean the bathroom", "mine", 1, share: [blocked.Id]))).StatusCode);   // not a person any more
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_share"));

        // shared with Cleo, given to Cleo: fine; to its owner: fine
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/edit", w.Ben.Token, Form("Clean the bathroom", "mine", 1, share: [w.Cleo.Id], assignee: w.Cleo.Id))).StatusCode);
        Assert.Equal(w.Cleo.Id, await k.SqlAsync("select assignee_id from item where id = $1", item));
        // a household item may be given to any person
        var bins = await ItemAsync(k, null, "Take out the bins");
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/edit", w.Anna.Token, Form("Take out the bins", "household", 1, assignee: w.Cleo.Id))).StatusCode);
        Assert.Equal(w.Cleo.Id, await k.SqlAsync("select assignee_id from item where id = $1", bins));
    }

    [Fact]
    public async Task A_rotation_needs_two_people_and_a_chore_and_excludes_an_assignee_and_keeps_its_order()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bins = await ItemAsync(k, null, "Take out the bins");
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/edit", w.Anna.Token, Form("Take out the bins", "household", 1, rota: [w.Ben.Id]))).StatusCode);                          // one person
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/edit", w.Anna.Token, Form("Take out the bins", "household", 1, assignee: w.Anna.Id, rota: [w.Ben.Id, w.Cleo.Id]))).StatusCode); // both
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_rotation"));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/edit", w.Anna.Token, Form("Take out the bins", "household", 1, rota: [w.Cleo.Id, w.Ben.Id, w.Anna.Id]))).StatusCode);
        // the order is the order posted: cleo, ben, anna
        Assert.Equal(3L, await CountAsync(k, "select count(*) from item_rotation where item_id = $1", bins));
        Assert.Equal(0, await k.SqlAsync("select sort from item_rotation where item_id = $1 and user_id = $2", bins, w.Cleo.Id));
        Assert.Equal(2, await k.SqlAsync("select sort from item_rotation where item_id = $1 and user_id = $2", bins, w.Anna.Id));
        // a task cannot rotate: the field is dropped, and a chore made a task stops rotating
        var tax = await ItemAsync(k, null, "Call the tax office", chore: false);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{tax}/edit", w.Anna.Token, Form("Call the tax office", "household", 1, rota: [w.Ben.Id, w.Cleo.Id], comes: "once"))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_rotation where item_id = $1", tax));
        var version = (await k.SqlAsync("select version from item where id = $1", bins))!.ToString()!;
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/edit", w.Anna.Token, Form("Take out the bins", "household", int.Parse(version), comes: "once"))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_rotation where item_id = $1", bins));
    }

    [Fact]
    public async Task Household_to_private_clears_the_assignment_and_private_to_household_clears_the_shares()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bins = await ItemAsync(k, null, "Take out the bins");
        await k.SqlAsync("insert into item_rotation (item_id, user_id, sort) values ($1, $2, 0), ($1, $3, 1)", bins, w.Ben.Id, w.Cleo.Id);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/edit", w.Ben.Token, Form("Take out the bins", "mine", 1))).StatusCode);
        Assert.Equal(w.Ben.Id, await k.SqlAsync("select owner_id from item where id = $1", bins));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_rotation where item_id = $1", bins));
        await ShareAsync(k, bins, w.Cleo.Id);
        var version = (await k.SqlAsync("select version from item where id = $1", bins))!.ToString()!;
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/edit", w.Ben.Token, Form("Take out the bins", "household", int.Parse(version)))).StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_share where item_id = $1", bins));
    }

    [Fact]
    public async Task An_item_given_to_a_person_carries_their_mark_on_the_others_lists()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bins = await ItemAsync(k, null, "Take out the bins");
        var plants = await ItemAsync(k, null, "Water the plants");
        await k.SqlAsync("update item set assignee_id = $2 where id = $1", bins, w.Ben.Id);
        var ben = await PageAsync(w, "/", w.Ben.Token);
        var anna = await PageAsync(w, "/", w.Anna.Token);
        Assert.Contains("Take out the bins", ben);
        Assert.Contains("Water the plants", ben);
        Assert.Contains("Take out the bins", anna);
        // another person's row carries their mark, one's own none
        Assert.Contains("ben", Persons(anna));
        Assert.DoesNotContain("ben", Persons(ben));
        _ = plants;
        // nothing is hidden: Anna may still tick it, and the completion counts for her
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/done", w.Anna.Token, Tick(Guid.CreateVersion7()))).StatusCode);
        Assert.Equal(w.Anna.Id, await k.SqlAsync("select done_by from completion where item_id = $1", bins));
    }

    [Fact]
    public async Task A_rotating_chore_stands_on_the_day_of_whoever_did_it_least_and_is_not_away_and_follows_who_did_it()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bins = await ItemAsync(k, null, "Take out the bins");
        await k.SqlAsync("insert into item_rotation (item_id, user_id, sort) values ($1, $2, 0), ($1, $3, 1), ($1, $4, 2)", bins, w.Anna.Id, w.Ben.Id, w.Cleo.Id);
        // anna did it twice, ben once, cleo never (long ago, so that the chore is due again today): cleo is next
        foreach (var (person, n) in new[] { (w.Anna.Id, 2), (w.Ben.Id, 1) })
            for (var d = 0; d < n; d++)
                await k.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date - 20 - $4, now() - interval '20 days', 'tap')", Guid.CreateVersion7(), bins, person, d);
        Assert.DoesNotContain("cleo", Persons(await PageAsync(w, "/", w.Cleo.Token)));
        Assert.Contains("cleo", Persons(await PageAsync(w, "/", w.Anna.Token)));
        Assert.Contains("cleo", Persons(await PageAsync(w, "/", w.Ben.Token)));
        // cleo is away today: ben is next
        await k.SqlAsync("insert into person_away (id, user_id, from_on, to_on) values ($1, $2, current_date - 1, current_date + 1)", Guid.CreateVersion7(), w.Cleo.Id);
        Assert.DoesNotContain("ben", Persons(await PageAsync(w, "/", w.Ben.Token)));
        Assert.Contains("ben", Persons(await PageAsync(w, "/", w.Cleo.Token)));
        // anyone may tick it, and it counts for who did it: anna ticks, so she now has three and ben (one) is still the one
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{bins}/done", w.Anna.Token, Tick(Guid.CreateVersion7()))).StatusCode);
        Assert.Equal(w.Anna.Id, await k.SqlAsync("select done_by from completion where item_id = $1 order by done_at desc limit 1", bins));
        // the item page names the turns
        var page = await PageAsync(w, $"/items/{bins}/window", w.Anna.Token);
        Assert.Contains("Reihum", page);
        Assert.Contains("Wer es gemacht hat", page);
    }

    [Fact]
    public async Task Any_adult_marks_any_adult_away_and_takes_it_back_and_a_wrong_span_or_person_is_refused()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var later = DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd");
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/away/new", w.Ben.Token, ("user", w.Cleo.Id.ToString()), ("from", today), ("to", later))).StatusCode);       // Ben marks Cleo
        Assert.Equal(1L, await CountAsync(k, "select count(*) from person_away where user_id = $1", w.Cleo.Id));
        Assert.Contains("cleo", await PageAsync(w, "/settings/away", w.Anna.Token));
        var id = await k.SqlAsync("select id from person_away limit 1");
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/settings/away/{id}/delete", w.Anna.Token)).StatusCode);                                                       // Anna takes it back
        Assert.Equal(0L, await CountAsync(k, "select count(*) from person_away"));
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/settings/away/{Guid.NewGuid()}/delete", w.Anna.Token)).StatusCode);

        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/away/new", w.Ben.Token, ("user", w.Cleo.Id.ToString()), ("from", later), ("to", today))).StatusCode);            // from after to
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/away/new", w.Ben.Token, ("user", w.Cleo.Id.ToString()), ("from", "2020-01-01"), ("to", "2020-01-05"))).StatusCode); // over already
        Assert.NotEqual(HttpStatusCode.SeeOther, (await k.PostAsync("/settings/away/new", w.Ben.Token, ("user", Guid.NewGuid().ToString()), ("from", today), ("to", later))).StatusCode);       // nobody
        var blocked = await k.AddPersonAsync("erin", "member");
        await k.SqlAsync("update users set state = 'blocked' where id = $1", blocked.Id);
        // the service's field is the form's control, so the refusal stands at the select (pages-4)
        var refused = await k.PostAsync("/settings/away/new", w.Ben.Token, ("user", blocked.Id.ToString()), ("from", today), ("to", later));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("field-error", await refused.Content.ReadAsStringAsync());
        Assert.Equal(0L, await CountAsync(k, "select count(*) from person_away"));
    }

    [Fact]
    public async Task The_sharing_and_assignment_services_say_not_found_to_strangers_forbidden_to_the_shared_and_drop_the_unshared_from_their_places()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await ItemAsync(k, w.Ben.Id);
        var household = await ItemAsync(k, null, "Water the plants");

        Assert.Equal(404, (await RunAsync<SharingInput, None, SaveSharing>(w, w.Anna.Token, new SharingInput(item, await VersionAsync(k, item), [w.Cleo.Id]))).Error!.Status);          // the administrator is no owner
        Assert.Equal(404, (await RunAsync<SharingInput, None, SaveSharing>(w, w.Cleo.Token, new SharingInput(item, await VersionAsync(k, item), [w.Cleo.Id]))).Error!.Status);          // not shared yet
        Assert.Equal(404, (await RunAsync<AssignmentInput, None, SaveAssignment>(w, w.Anna.Token, new AssignmentInput(item, await VersionAsync(k, item), w.Ben.Id, []))).Error!.Status);
        Assert.Equal(400, (await RunAsync<SharingInput, None, SaveSharing>(w, w.Ben.Token, new SharingInput(household, await VersionAsync(k, household), [w.Cleo.Id]))).Error!.Status);    // a household item has no sharing
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_share"));

        Assert.True((await RunAsync<SharingInput, None, SaveSharing>(w, w.Ben.Token, new SharingInput(item, await VersionAsync(k, item), [w.Cleo.Id, w.Anna.Id, w.Ben.Id]))).Ok);       // the owner in the list is dropped
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item_share where item_id = $1", item));
        Assert.Equal(403, (await RunAsync<SharingInput, None, SaveSharing>(w, w.Cleo.Token, new SharingInput(item, await VersionAsync(k, item), []))).Error!.Status);                  // shared people do not change the sharing
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item_share where item_id = $1", item));
        // a shared person may give it: to themselves, to the owner; not to someone it is not shared with
        Assert.True((await RunAsync<AssignmentInput, None, SaveAssignment>(w, w.Cleo.Token, new AssignmentInput(item, await VersionAsync(k, item), w.Cleo.Id, []))).Ok);
        Assert.Equal(400, (await RunAsync<AssignmentInput, None, SaveAssignment>(w, w.Cleo.Token, new AssignmentInput(item, await VersionAsync(k, item), (await k.AddPersonAsync("dana", "member")).Id, []))).Error!.Status);
        Assert.Equal(w.Cleo.Id, await k.SqlAsync("select assignee_id from item where id = $1", item));
        // a rotation of the owner, Cleo and Anna; then Cleo and Anna lose the item: the rotation and the assignment go with them
        Assert.True((await RunAsync<AssignmentInput, None, SaveAssignment>(w, w.Ben.Token, new AssignmentInput(item, await VersionAsync(k, item), null, [w.Ben.Id, w.Cleo.Id, w.Anna.Id]))).Ok);
        Assert.Equal(3L, await CountAsync(k, "select count(*) from item_rotation where item_id = $1", item));
        Assert.True((await RunAsync<SharingInput, None, SaveSharing>(w, w.Ben.Token, new SharingInput(item, await VersionAsync(k, item), [w.Anna.Id]))).Ok);
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item_rotation where item_id = $1", item));                                           // cleo is out, ben and anna stay
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_rotation where item_id = $1 and user_id = $2", item, w.Cleo.Id));
        Assert.True((await RunAsync<AssignmentInput, None, SaveAssignment>(w, w.Ben.Token, new AssignmentInput(item, await VersionAsync(k, item), w.Anna.Id, []))).Ok);
        Assert.True((await RunAsync<SharingInput, None, SaveSharing>(w, w.Ben.Token, new SharingInput(item, await VersionAsync(k, item), []))).Ok);
        Assert.IsType<DBNull>(await k.SqlAsync("select assignee_id from item where id = $1", item));                                                       // anna was the assignee
        // a stale version is refused (409) and changes nothing
        var stale = await VersionAsync(k, item);
        Assert.Equal(409, (await RunAsync<SharingInput, None, SaveSharing>(w, w.Ben.Token, new SharingInput(item, stale - 1, [w.Cleo.Id]))).Error!.Status);
        Assert.Equal(409, (await RunAsync<AssignmentInput, None, SaveAssignment>(w, w.Ben.Token, new AssignmentInput(item, stale - 1, w.Ben.Id, []))).Error!.Status);
        Assert.Equal(stale, await VersionAsync(k, item));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item_share where item_id = $1", item));
        // people: the active adults only
        var blocked = await k.AddPersonAsync("erin", "member");
        await k.SqlAsync("update users set state = 'blocked' where id = $1", blocked.Id);
        var people = (await RunAsync<None, PersonRow[], ListPeople>(w, w.Ben.Token, new None())).Value;
        Assert.Equal(["anna", "ben", "cleo", "dana"], people.Select(p => p.Name));
    }

    /// <summary>The words of the rows' second lines: the person of a row stands there.</summary>
    private static string[] Persons(string page) => [.. System.Text.RegularExpressions.Regex.Matches(page, "<span class=\"tick-sub\">(.*?)</a>", System.Text.RegularExpressions.RegexOptions.Singleline)
        .SelectMany(line => System.Text.RegularExpressions.Regex.Matches(line.Groups[1].Value, "<span>([^<]*)</span>").Select(m => m.Groups[1].Value))];
}
