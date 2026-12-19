using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Todo.Services;

namespace Todo.Tests;

/// <summary>
/// The door calendar plans through (docs/ARCHITECTURE.md, section 9), against a real PostgreSQL: only an app connected with the scope "plan" gets in; it is told about people who sign in through the hub here and have the switch on
/// (never a local account, never a switch that is off); an item shows to a person exactly as to the person's own page, and never with a note; the cursor and its 410; progress through the same rules as a tick, idempotent, and
/// "not found" for another person's private item however it was guessed.
/// </summary>
public class CalendarDoorTests
{
    private sealed record World(AppKit Kit, string Key, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben, (Guid Id, string Token) Cleo, (Guid Id, string Token) Dora) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();
    }

    /// <summary>
    /// Anna (admin), Ben, Cleo and Dora (members). Anna and Ben sign in through the hub (a sub) and have the switch on; Cleo has a sub and the switch off; Dora has the switch on and no sub (a local account).
    /// </summary>
    private static async Task<World> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        var w = new World(kit, await KeyAsync(kit, "plan"), await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"), await kit.AddPersonAsync("cleo", "member"), await kit.AddPersonAsync("dora", "member"));
        await kit.SqlAsync("update users set hub_sub = 'sub-anna' where id = $1", w.Anna.Id);
        await kit.SqlAsync("update users set hub_sub = 'sub-ben' where id = $1", w.Ben.Id);
        await kit.SqlAsync("update users set hub_sub = 'sub-cleo' where id = $1", w.Cleo.Id);
        foreach (var p in new[] { w.Anna.Id, w.Ben.Id, w.Dora.Id }) await kit.SqlAsync("insert into person_plan (user_id) values ($1)", p);
        return w;
    }

    private static int _origin;

    /// <summary>The key of a connected app that holds the scopes, as the base's connect would have made it (only its hash is stored).</summary>
    private static async Task<string> KeyAsync(AppKit kit, params string[] scopes)
    {
        var key = ConnectRules.NewKey();
        await kit.SqlAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values ($1, $2, 'calendar', 'https://calendar.example.com/back', $3, $4, now())",
            Guid.NewGuid(), $"https://calendar{Interlocked.Increment(ref _origin)}.example.com", scopes, ConnectRules.Hash(key));
        return key;
    }

    private static HttpRequestMessage Req(HttpMethod method, string url, string? key, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (key is not null) request.Headers.Authorization = new("Bearer", key);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> CallAsync(World w, HttpMethod method, string url, string? key, object? body = null)
    {
        var response = await w.Kit.Client.SendAsync(Req(method, url, key, body));
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : default, text);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> ReadAsync(World w, string? since = null, string? key = null) =>
        CallAsync(w, HttpMethod.Get, "/api/v1/plannable" + (since is null ? "" : "?since=" + Uri.EscapeDataString(since)), key ?? w.Key);

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> ProgressAsync(World w, Guid item, string occurrence, string sub, string state, string? at = null, string? key = null) =>
        CallAsync(w, HttpMethod.Put, $"/api/v1/items/{item}/{occurrence}/progress", key ?? w.Key, new { sub, state, at });

    private static JsonElement Person(JsonElement body, string sub) => body.GetProperty("people").EnumerateArray().Single(p => p.GetProperty("sub").GetString() == sub);

    private static string[] Titles(JsonElement body, string sub) => [.. Person(body, sub).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()!).Order()];

    private static async Task<Guid> TaskAsync(AppKit kit, Guid? owner, string title, string extra = "", params object?[] args)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync($"insert into item (id, owner_id, title, due_on{(extra.Length > 0 ? ", " + extra.Split('=')[0] : "")}) values ($1, $2, $3, current_date + 3{(extra.Length > 0 ? ", " + extra.Split('=')[1] : "")})", [id, owner, title, .. args]);
        return id;
    }

    private static async Task<long> CountAsync(AppKit kit, string sql, params object?[] args) => (long)(await kit.SqlAsync(sql, args))!;

    /// <summary>All the changes so far are old enough for the reader to count them as settled (the cursor trails the newest change by five seconds).</summary>
    private static Task AgeAsync(AppKit kit) => kit.SqlAsync("update plan_change set at = now() - interval '1 minute'");

    // ---- the key ----

    [Fact]
    public async Task The_door_is_closed_without_a_key_with_a_wrong_key_with_another_scope_and_with_a_taken_back_key()
    {
        await using var w = await StartAsync();
        var onlyTools = await KeyAsync(w.Kit, "tools");
        var taken = await KeyAsync(w.Kit, "plan");
        await w.Kit.SqlAsync("update connected_apps set key_hash = null, revoked_at = now() where key_hash = $1", ConnectRules.Hash(taken));
        await TaskAsync(w.Kit, w.Anna.Id, "Anna's own");

        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(w, HttpMethod.Get, "/api/v1/plannable", null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsync(w, key: "cak_not-a-key-at-all")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsync(w, key: onlyTools)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsync(w, key: taken)).Status);
        var item = await TaskAsync(w.Kit, w.Anna.Id, "Guarded");
        Assert.Equal(HttpStatusCode.Unauthorized, (await ProgressAsync(w, item, "-", "sub-anna", "done", key: onlyTools)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(w, HttpMethod.Put, $"/api/v1/items/{item}/-/progress", null, new { sub = "sub-anna", state = "done" })).Status);
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from completion"));
        // a session cookie opens nothing under the door either
        var cookie = w.Kit.Get("/api/v1/plannable", w.Anna.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.Client.SendAsync(cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(w)).Status);
    }

    // ---- who is told about, and what ----

    [Fact]
    public async Task Only_people_of_the_hub_with_the_switch_on_are_listed_and_each_sees_only_what_they_see_and_never_a_note()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var area = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Garden')", area, w.Anna.Id);
        await TaskAsync(k, null, "Household task", "note='SECRET-NOTE-ONE'");
        await TaskAsync(k, w.Anna.Id, "Anna private", "note='SECRET-NOTE-TWO'");
        await TaskAsync(k, w.Ben.Id, "Ben private", "note='SECRET-NOTE-THREE'");
        await TaskAsync(k, w.Cleo.Id, "Cleo private");
        await TaskAsync(k, w.Dora.Id, "Dora private");
        var benArea = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Ben only')", benArea, w.Ben.Id);
        var shared = await TaskAsync(k, w.Ben.Id, "Shared with Anna", "area_id=$4", benArea);
        await k.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", shared, w.Anna.Id);
        var rich = await TaskAsync(k, w.Anna.Id, "Prune", "area_id=$4", area);
        await k.SqlAsync("update item set minutes = 90, min_part_minutes = 30, splittable = true, not_before = current_date + 1, priority = 1 where id = $1", rich);
        await TaskAsync(k, w.Anna.Id, "Done already", "state='done'");
        await TaskAsync(k, w.Anna.Id, "Paused", "paused=true");

        var read = await ReadAsync(w);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.True(read.Body.GetProperty("full").GetBoolean());
        Assert.Equal(["sub-anna", "sub-ben"], read.Body.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("sub").GetString()).Order().ToArray());      // not Cleo (switch off), not Dora (no sub)
        Assert.Equal(new[] { "Household task", "Anna private", "Prune", "Shared with Anna" }.Order().ToArray(), Titles(read.Body, "sub-anna"));
        Assert.Equal(new[] { "Ben private", "Household task", "Shared with Anna" }.Order().ToArray(), Titles(read.Body, "sub-ben"));
        Assert.DoesNotContain("SECRET-NOTE", read.Text);
        Assert.DoesNotContain("note", read.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cleo private", read.Text);
        Assert.DoesNotContain("Dora private", read.Text);

        var prune = Person(read.Body, "sub-anna").GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "Prune");
        Assert.Equal((rich.ToString(), "-", "Garden", 90, 30, true, 1, "open"),
            (prune.GetProperty("id").GetString(), prune.GetProperty("occurrence").GetString(), prune.GetProperty("area").GetString(), prune.GetProperty("minutes").GetInt32(), prune.GetProperty("minPartMinutes").GetInt32(),
                prune.GetProperty("splittable").GetBoolean(), prune.GetProperty("priority").GetInt32(), prune.GetProperty("state").GetString()));
        Assert.Equal(await k.SqlAsync("select to_char(current_date + 3, 'YYYY-MM-DD')"), prune.GetProperty("dueOn").GetString());
        Assert.Equal(1, prune.GetProperty("version").GetInt32());
        // another person's private area is no name on the shared item
        var sharedItem = Person(read.Body, "sub-anna").GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "Shared with Anna");
        Assert.False(sharedItem.TryGetProperty("area", out _));
        Assert.DoesNotContain("Ben only", Person(read.Body, "sub-anna").ToString());
        Assert.Equal("Ben only", Person(read.Body, "sub-ben").GetProperty("items").EnumerateArray().Single(i => i.GetProperty("title").GetString() == "Shared with Anna").GetProperty("area").GetString());
    }

    [Fact]
    public async Task A_chore_is_listed_with_its_open_occurrence_the_derived_due_day()
    {
        await using var w = await StartAsync();
        var chore = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, 'Water the plants', 'every', 3, 'day', current_date + 2)", chore, w.Anna.Id);
        var due = (string)(await w.Kit.SqlAsync("select to_char(current_date + 2, 'YYYY-MM-DD')"))!;

        var item = Person((await ReadAsync(w)).Body, "sub-anna").GetProperty("items").EnumerateArray().Single();
        Assert.Equal((due, due), (item.GetProperty("occurrence").GetString(), item.GetProperty("dueOn").GetString()));
    }

    [Fact]
    public async Task The_next_open_step_of_a_project_is_planned_and_not_the_project_and_the_next_one_follows_a_tick()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var project = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, holds, due_on, priority) values ($1, $2, 'Paint the shed', 'project', current_date + 10, 1)", project, w.Anna.Id);
        var step1 = Guid.CreateVersion7();
        var step2 = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, parent_id, title, position, minutes) values ($1, $2, $3, 'Sand', 1, 60), ($4, $2, $3, 'Prime', 2, 45)", step1, w.Anna.Id, project, step2);
        await AgeAsync(k);

        var first = await ReadAsync(w);
        Assert.Equal(["Sand"], Titles(first.Body, "sub-anna"));
        var sand = Person(first.Body, "sub-anna").GetProperty("items")[0];
        Assert.Equal(("Paint the shed", 1, "open", 60), (sand.GetProperty("project").GetString(), sand.GetProperty("priority").GetInt32(), sand.GetProperty("state").GetString(), sand.GetProperty("minutes").GetInt32()));
        Assert.Empty(Titles(first.Body, "sub-ben"));                                                  // the steps of Anna's private project are not Ben's

        var done = await ProgressAsync(w, step1, "-", "sub-anna", "done");
        Assert.Equal((HttpStatusCode.OK, true), (done.Status, done.Body.GetProperty("changed").GetBoolean()));
        var delta = await ReadAsync(w, first.Body.GetProperty("cursor").GetString());
        Assert.False(delta.Body.GetProperty("full").GetBoolean());
        var items = Person(delta.Body, "sub-anna").GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("title").GetString()!, i => i.GetProperty("state").GetString());
        Assert.Equal(("done", "open"), (items["Sand"], items["Prime"]));
    }

    // ---- the cursor ----

    [Fact]
    public async Task A_read_since_a_cursor_gives_only_what_changed_and_what_is_gone()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var a = await TaskAsync(k, w.Anna.Id, "Stays");
        var b = await TaskAsync(k, w.Anna.Id, "Changes");
        var c = await TaskAsync(k, w.Anna.Id, "Goes");
        await AgeAsync(k);
        var full = await ReadAsync(w);
        var cursor = full.Body.GetProperty("cursor").GetString()!;
        Assert.Equal(3, Person(full.Body, "sub-anna").GetProperty("items").GetArrayLength());

        await k.SqlAsync("update item set title = 'Changed', version = version + 1 where id = $1", b);
        await k.SqlAsync("delete from item where id = $1", c);
        var delta = await ReadAsync(w, cursor);
        Assert.Equal(HttpStatusCode.OK, delta.Status);
        Assert.False(delta.Body.GetProperty("full").GetBoolean());
        Assert.Equal(["Changed"], Titles(delta.Body, "sub-anna"));
        Assert.Equal([c.ToString()], delta.Body.GetProperty("gone").EnumerateArray().Select(g => g.GetString()).ToArray());
        Assert.Equal(2, Person(delta.Body, "sub-anna").GetProperty("items")[0].GetProperty("version").GetInt32());

        // the cursor of the answer moves on; nothing changed since: nothing comes
        await AgeAsync(k);
        var next = (await ReadAsync(w)).Body.GetProperty("cursor").GetString()!;
        var again = await ReadAsync(w, next);
        Assert.Empty(Titles(again.Body, "sub-anna"));
        Assert.Empty(again.Body.GetProperty("gone").EnumerateArray());
        Assert.NotEqual(Guid.Empty, a);
    }

    [Fact]
    public async Task A_task_that_becomes_a_project_is_told_to_the_calendar_as_waiting()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = await TaskAsync(k, w.Anna.Id, "Becomes a project");
        await AgeAsync(k);
        var full = await ReadAsync(w);
        Assert.Equal("open", Person(full.Body, "sub-anna").GetProperty("items")[0].GetProperty("state").GetString());
        var cursor = full.Body.GetProperty("cursor").GetString()!;

        await k.SqlAsync("update item set holds = 'project', version = version + 1 where id = $1", item);
        var delta = await ReadAsync(w, cursor);
        Assert.Equal(HttpStatusCode.OK, delta.Status);
        var told = Person(delta.Body, "sub-anna").GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == item.ToString());
        Assert.Equal("waiting", told.GetProperty("state").GetString());
        // a full read never lists a project itself
        Assert.Empty(Titles((await ReadAsync(w)).Body, "sub-anna"));
    }

    [Fact]
    public async Task A_finished_item_comes_back_once_as_done_and_a_new_item_is_found()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var task = await TaskAsync(k, w.Anna.Id, "To finish");
        await AgeAsync(k);
        var cursor = (await ReadAsync(w)).Body.GetProperty("cursor").GetString()!;
        // ticked on the page of todo meanwhile
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{task}/done", w.Anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);
        var fresh = await TaskAsync(k, w.Ben.Id, "Brand new");

        var delta = await ReadAsync(w, cursor);
        var states = Person(delta.Body, "sub-anna").GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("title").GetString(), i.GetProperty("state").GetString())).ToArray();
        Assert.Equal([("To finish", "done")], states);
        Assert.Equal(["Brand new"], Titles(delta.Body, "sub-ben"));
        Assert.NotEqual(Guid.Empty, fresh);
    }

    [Fact]
    public async Task A_cursor_that_cannot_be_used_is_410_and_a_cursor_that_is_not_ours_is_400()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var task = await TaskAsync(k, w.Anna.Id, "Anything");
        await AgeAsync(k);
        var cursor = (await ReadAsync(w)).Body.GetProperty("cursor").GetString()!;
        Assert.True(Cursor.TryDecode(cursor, 3, out var parts));
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(w, cursor)).Status);

        // not ours
        foreach (var junk in new[] { "abc", "e30", Cursor.Encode("p9", "1", parts[2]), Cursor.Encode("p1", "-5", parts[2]), Cursor.Encode("p1", "x", parts[2]), new string('a', 300) })
            Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(w, junk)).Status);

        // ahead of the log (a restored backup)
        var future = await ReadAsync(w, Cursor.Encode("p1", "99999999", parts[2]));
        Assert.Equal((HttpStatusCode)410, future.Status);
        Assert.Equal("cursor_expired", future.Body.GetProperty("error").GetString());

        // another person plans now (or none): the people changed, so everything is read again
        await k.SqlAsync("insert into person_plan (user_id) values ($1)", w.Cleo.Id);
        Assert.Equal((HttpStatusCode)410, (await ReadAsync(w, cursor)).Status);
        var all = await ReadAsync(w);
        Assert.True(all.Body.GetProperty("full").GetBoolean());
        Assert.Contains("sub-cleo", all.Text);
        var cursor2 = all.Body.GetProperty("cursor").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(w, cursor2)).Status);
        await k.SqlAsync("delete from person_plan where user_id = $1", w.Cleo.Id);
        Assert.Equal((HttpStatusCode)410, (await ReadAsync(w, cursor2)).Status);

        // a sharing may take an item away from a person without a row of its own: everything is read again
        var cursor3 = (await ReadAsync(w)).Body.GetProperty("cursor").GetString()!;
        await k.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", task, w.Ben.Id);
        Assert.Equal((HttpStatusCode)410, (await ReadAsync(w, cursor3)).Status);

        // older than the log keeps
        var cursor4 = (await ReadAsync(w)).Body.GetProperty("cursor").GetString()!;
        await k.SqlAsync("insert into plan_change (item_id) select gen_random_uuid() from generate_series(1, 10100)");
        Assert.Equal((HttpStatusCode)410, (await ReadAsync(w, cursor4)).Status);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(w)).Status);
    }

    // ---- progress ----

    [Fact]
    public async Task Done_on_a_task_writes_one_completion_of_that_person_from_calendar_and_a_second_report_changes_nothing()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var task = await TaskAsync(k, w.Anna.Id, "Call the plumber");

        var first = await ProgressAsync(w, task, "-", "sub-anna", "done");
        Assert.Equal((HttpStatusCode.OK, "done", true), (first.Status, first.Body.GetProperty("state").GetString(), first.Body.GetProperty("changed").GetBoolean()));
        var second = await ProgressAsync(w, task, "-", "sub-anna", "done");
        Assert.Equal((HttpStatusCode.OK, "done", false), (second.Status, second.Body.GetProperty("state").GetString(), second.Body.GetProperty("changed").GetBoolean()));

        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1", task));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1 and source = 'calendar' and done_by = $2 and due_on is not null", task, w.Anna.Id));
        Assert.Equal("done", await k.SqlAsync("select state from item where id = $1", task));
        Assert.Equal(2, await k.SqlAsync("select version from item where id = $1", task));
    }

    [Fact]
    public async Task The_first_app_to_tick_wins_in_both_orders()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var byPage = await TaskAsync(k, w.Anna.Id, "Ticked on the page first");
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{byPage}/done", w.Anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);
        var late = await ProgressAsync(w, byPage, "-", "sub-anna", "done");
        Assert.Equal((HttpStatusCode.OK, false), (late.Status, late.Body.GetProperty("changed").GetBoolean()));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1", byPage));

        var byCalendar = await TaskAsync(k, w.Anna.Id, "Ticked in the calendar first");
        Assert.True((await ProgressAsync(w, byCalendar, "-", "sub-anna", "done")).Body.GetProperty("changed").GetBoolean());
        await k.PostAsync($"/items/{byCalendar}/done", w.Anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1 and source = 'calendar'", byCalendar));
    }

    [Fact]
    public async Task Done_on_a_chore_settles_its_open_occurrence_once_an_earlier_one_is_settled_already_and_a_later_one_is_unknown()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var chore = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, 'Water the plants', 'every', 1, 'day', current_date + 2)", chore, w.Anna.Id);
        var due = (string)(await k.SqlAsync("select to_char(current_date + 2, 'YYYY-MM-DD')"))!;
        var later = (string)(await k.SqlAsync("select to_char(current_date + 9, 'YYYY-MM-DD')"))!;

        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, chore, "-", "sub-anna", "done")).Status);                  // a chore needs its occurrence
        var unknown = await ProgressAsync(w, chore, later, "sub-anna", "done");
        Assert.Equal((HttpStatusCode.BadRequest, "occurrence.unknown"), (unknown.Status, unknown.Body.GetProperty("error").GetString()));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));

        var done = await ProgressAsync(w, chore, due, "sub-anna", "done");
        Assert.Equal((HttpStatusCode.OK, true), (done.Status, done.Body.GetProperty("changed").GetBoolean()));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1 and source = 'calendar' and due_on = $2::date", chore, due));
        var again = await ProgressAsync(w, chore, due, "sub-anna", "done");
        Assert.Equal((HttpStatusCode.OK, false), (again.Status, again.Body.GetProperty("changed").GetBoolean()));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1", chore));

        // the open occurrence moved on; calendar sees the new one
        var item = Person((await ReadAsync(w)).Body, "sub-anna").GetProperty("items").EnumerateArray().Single();
        Assert.NotEqual(due, item.GetProperty("occurrence").GetString());
        // a task never takes a day
        var task = await TaskAsync(k, w.Anna.Id, "A task");
        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, task, due, "sub-anna", "done")).Status);
    }

    [Fact]
    public async Task Progress_is_refused_for_a_switch_that_is_off_a_local_account_and_an_unknown_person_and_for_another_persons_private_item_it_is_not_found()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var annas = await TaskAsync(k, w.Anna.Id, "Anna's private");
        var cleos = await TaskAsync(k, w.Cleo.Id, "Cleo's private");
        var doras = await TaskAsync(k, w.Dora.Id, "Dora's private");
        var household = await TaskAsync(k, null, "Household");

        foreach (var (sub, item) in new[] { ("sub-cleo", cleos), ("sub-dora", doras), ("nobody", household) })
        {
            var r = await ProgressAsync(w, item, "-", sub, "done");
            Assert.Equal((HttpStatusCode.Forbidden, "plan.off"), (r.Status, r.Body.GetProperty("error").GetString()));
        }
        // an empty sub is no way to Dora, whose row has none
        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, doras, "-", "", "done")).Status);

        // Ben plans, but Anna's private item is not his: not found, whatever state is reported
        foreach (var state in new[] { "done", "planned", "skipped" })
            Assert.Equal(HttpStatusCode.NotFound, (await ProgressAsync(w, annas, "-", "sub-ben", state)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ProgressAsync(w, Guid.CreateVersion7(), "-", "sub-ben", "done")).Status);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));
        Assert.Equal("open", await k.SqlAsync("select state from item where id = $1", annas));

        // a household item is Ben's to report on; a shared one too
        Assert.Equal(HttpStatusCode.OK, (await ProgressAsync(w, household, "-", "sub-ben", "done")).Status);
        var sharedOne = await TaskAsync(k, w.Anna.Id, "Shared with Ben");
        await k.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", sharedOne, w.Ben.Id);
        Assert.Equal(HttpStatusCode.OK, (await ProgressAsync(w, sharedOne, "-", "sub-ben", "done")).Status);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1 and done_by = $2", sharedOne, w.Ben.Id));
    }

    [Fact]
    public async Task Planned_and_skipped_are_acknowledged_and_change_nothing_and_bad_input_is_400()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var task = await TaskAsync(k, w.Anna.Id, "Plan me");
        foreach (var state in new[] { "planned", "skipped" })
        {
            var r = await ProgressAsync(w, task, "-", "sub-anna", state, "2026-12-05T10:00:00Z");
            Assert.Equal((HttpStatusCode.OK, state, false), (r.Status, r.Body.GetProperty("state").GetString(), r.Body.GetProperty("changed").GetBoolean()));
        }
        Assert.Equal((0L, 1), (await CountAsync(k, "select count(*) from completion"), await k.SqlAsync("select version from item where id = $1", task)));

        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, task, "-", "sub-anna", "finished")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, task, "tomorrow", "sub-anna", "done")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, task, "-", "", "done")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, task, "-", "sub-anna", "done", at: DateTimeOffset.UtcNow.AddHours(2).ToString("o"))).Status);          // not in the future
        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, task, "-", "sub-anna", "done", at: DateTimeOffset.UtcNow.AddDays(-400).ToString("o"))).Status);       // not more than a year back
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));

        // done at a time of a day before: that day is the day done
        var yesterday = DateTimeOffset.UtcNow.AddDays(-1).ToString("o");
        Assert.Equal(HttpStatusCode.OK, (await ProgressAsync(w, task, "-", "sub-anna", "done", at: yesterday)).Status);
        Assert.Equal(DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd"), await k.SqlAsync("select to_char(done_on, 'YYYY-MM-DD') from completion where item_id = $1", task));
    }

    [Fact]
    public async Task Calendar_cannot_report_a_project_a_dropped_item_or_a_line_of_a_checklist()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var project = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, holds, due_on) values ($1, $2, 'A project', 'project', current_date)", project, w.Anna.Id);
        var dropped = await TaskAsync(k, w.Anna.Id, "Dropped", "state='dropped'");
        var list = Guid.CreateVersion7();
        var line = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, holds, due_on) values ($1, $2, 'A checklist', 'checklist', current_date)", list, w.Anna.Id);
        await k.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'A line', 1)", line, w.Anna.Id, list);

        Assert.Equal(HttpStatusCode.BadRequest, (await ProgressAsync(w, project, "-", "sub-anna", "done")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await ProgressAsync(w, dropped, "-", "sub-anna", "done")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ProgressAsync(w, line, "-", "sub-anna", "done")).Status);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));
    }

    // ---- the cursor against long transactions and the trimmed log ----

    [Fact]
    public async Task A_transaction_that_stays_open_is_never_passed_by_the_cursor_and_its_rows_are_read_when_it_commits()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        await using var conn = await k.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var slow = Guid.CreateVersion7();
        await using (var cmd = new Npgsql.NpgsqlCommand("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Slow', current_date + 3)", conn, tx) { Parameters = { new() { Value = slow }, new() { Value = w.Anna.Id } } })
            await cmd.ExecuteNonQueryAsync();
        await TaskAsync(k, w.Anna.Id, "Quick");                                       // committed after the slow one took its number
        await Task.Delay(TimeSpan.FromSeconds(5.5));                                 // older than the settle time of five seconds, but newer than the open transaction

        var first = await ReadAsync(w);
        Assert.Equal(["Quick"], Titles(first.Body, "sub-anna"));
        await tx.CommitAsync();
        var next = await ReadAsync(w, first.Body.GetProperty("cursor").GetString());
        Assert.Equal(HttpStatusCode.OK, next.Status);
        Assert.Contains("Slow", Titles(next.Body, "sub-anna"));
    }

    [Fact]
    public async Task The_log_is_trimmed_only_beyond_twice_the_window_so_a_valid_cursor_never_loses_a_row()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        await k.SqlAsync("select count(plan_log(gen_random_uuid(), false)) from generate_series(1, 20400)");
        var newest = (long)(await k.SqlAsync("select max(seq) from plan_change"))!;
        var oldest = (long)(await k.SqlAsync("select min(seq) from plan_change"))!;
        Assert.True(oldest <= newest - ReadPlannable.Retained, $"oldest {oldest}, newest {newest}");        // everything a cursor of the window needs is still there
        Assert.True(newest - oldest < 2 * ReadPlannable.Retained + 200);                                      // and it is still trimmed
    }

    [Fact]
    public async Task A_read_over_the_cap_is_refused_and_never_cut_silently()
    {
        await using var w = await StartAsync();
        await w.Kit.SqlAsync("insert into item (id, owner_id, title) select gen_random_uuid(), $1, 'T' || g from generate_series(1, $2) g", w.Anna.Id, ReadPlannable.MaxRows + 1);
        var read = await ReadAsync(w);
        Assert.Equal(((HttpStatusCode)413, "plan.too_many"), (read.Status, read.Body.GetProperty("error").GetString()));
    }

    // ---- progress: a day before, and steps ----

    [Fact]
    public async Task A_report_for_a_day_before_the_newest_completion_is_settled_as_the_history_stood_before_that_day()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var chore = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, 'Water the plants', 'every', 1, 'day', current_date - 3)", chore, w.Anna.Id);
        var first = (string)(await k.SqlAsync("select to_char(current_date - 3, 'YYYY-MM-DD')"))!;
        Assert.True((await ProgressAsync(w, chore, first, "sub-anna", "done")).Body.GetProperty("changed").GetBoolean());              // today
        var open = Person((await ReadAsync(w)).Body, "sub-anna").GetProperty("items").EnumerateArray().Single().GetProperty("occurrence").GetString()!;
        Assert.NotEqual(first, open);

        var yesterday = DateTimeOffset.UtcNow.AddDays(-1).ToString("o");
        var late = await ProgressAsync(w, chore, open, "sub-anna", "done", yesterday);
        Assert.Equal((HttpStatusCode.OK, true), (late.Status, late.Body.GetProperty("changed").GetBoolean()));
        // it settles what was due before yesterday (the first day), not the occurrence that is open now
        Assert.Equal(1L, await CountAsync(k, "select count(*) from completion where item_id = $1 and source = 'calendar' and done_on = current_date - 1 and due_on = current_date - 3", chore));
    }

    [Fact]
    public async Task A_step_is_reported_only_while_it_is_the_one_to_do_and_a_done_step_stays_done()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var project = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, holds, due_on) values ($1, $2, 'Paint the shed', 'project', current_date + 10)", project, w.Anna.Id);
        Guid a = Guid.CreateVersion7(), b = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'Sand', 1), ($4, $2, $3, 'Prime', 2)", a, w.Anna.Id, project, b);

        var early = await ProgressAsync(w, b, "-", "sub-anna", "done");
        Assert.Equal((HttpStatusCode.Conflict, "item.waiting"), (early.Status, early.Body.GetProperty("error").GetString()));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));

        await k.SqlAsync("update item set paused = true where id = $1", project);
        Assert.Equal("item.paused", (await ProgressAsync(w, a, "-", "sub-anna", "done")).Body.GetProperty("error").GetString());
        await k.SqlAsync("update item set paused = false, state = 'dropped' where id = $1", project);
        Assert.Equal("item.closed", (await ProgressAsync(w, a, "-", "sub-anna", "done")).Body.GetProperty("error").GetString());
        await k.SqlAsync("update item set state = 'open' where id = $1", project);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from completion"));

        Assert.True((await ProgressAsync(w, a, "-", "sub-anna", "done")).Body.GetProperty("changed").GetBoolean());
        Assert.False((await ProgressAsync(w, a, "-", "sub-anna", "done")).Body.GetProperty("changed").GetBoolean());                  // the first step is done: said again, nothing more
        Assert.True((await ProgressAsync(w, b, "-", "sub-anna", "done")).Body.GetProperty("changed").GetBoolean());                   // now it is the next one
        Assert.Equal(2L, await CountAsync(k, "select count(*) from completion"));
    }

    // ---- a task sent from calendar (POST /api/v1/items) ----

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> SendAsync(World w, object body, string? key = null) =>
        CallAsync(w, HttpMethod.Post, "/api/v1/items", key ?? w.Key, body);

    [Fact]
    public async Task A_task_sent_twice_with_the_same_ref_is_one_item_and_the_second_call_says_it_was_not_made_now()
    {
        await using var w = await StartAsync();
        var first = await SendAsync(w, new { sub = "sub-anna", @ref = "task-1", title = "  Call the plumber ", dueOn = "2026-12-20", dueTime = "09:30", minutes = 15, note = " ask about the leak " });
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.True(first.Body.GetProperty("created").GetBoolean());
        var id = first.Body.GetProperty("id").GetGuid();
        Assert.Equal(1, first.Body.GetProperty("version").GetInt32());

        var again = await SendAsync(w, new { sub = "sub-anna", @ref = "task-1", title = "Changed title" });
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.False(again.Body.GetProperty("created").GetBoolean());
        Assert.Equal(id, again.Body.GetProperty("id").GetGuid());
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from item"));
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from delivered"));

        // a private task of Anna, no area, a one-off task, as the item is on the page
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from item where id = $1 and owner_id = $2 and created_by = $2 and area_id is null and parent_id is null and rule_kind is null and holds is null and title = 'Call the plumber' and note = 'ask about the leak' and due_on = '2026-12-20' and due_time = '09:30' and minutes = 15 and state = 'open'", id, w.Anna.Id));

        // another ref is another item
        var other = await SendAsync(w, new { sub = "sub-anna", @ref = "task-2", title = "Another" });
        Assert.NotEqual(id, other.Body.GetProperty("id").GetGuid());
        Assert.Equal(2L, await CountAsync(w.Kit, "select count(*) from item"));
    }

    [Fact]
    public async Task Equal_calls_at_the_same_moment_end_with_one_item()
    {
        await using var w = await StartAsync();
        var calls = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendAsync(w, new { sub = "sub-anna", @ref = "race", title = "Once" })));
        Assert.All(calls, c => Assert.Equal(HttpStatusCode.OK, c.Status));
        Assert.Single(calls.Select(c => c.Body.GetProperty("id").GetGuid()).Distinct());
        Assert.Equal(1, calls.Count(c => c.Body.GetProperty("created").GetBoolean()));
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from item"));
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from delivered"));
    }

    [Fact]
    public async Task A_sent_task_with_the_switch_off_a_local_account_or_an_unknown_person_is_not_found_and_nothing_is_written()
    {
        await using var w = await StartAsync();
        foreach (var sub in new[] { "sub-cleo", "sub-nobody" })      // Cleo: a sub and the switch off; nobody: no such person (Dora, a local account with the switch on, has no sub to name)
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(w, new { sub, @ref = "r", title = "Nope" })).Status);
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from item"));
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from delivered"));
    }

    [Fact]
    public async Task A_sent_task_lands_only_in_the_list_of_the_person_named_and_stays_invisible_to_the_others()
    {
        await using var w = await StartAsync();
        var sent = await SendAsync(w, new { sub = "sub-anna", @ref = "mine", title = "Anna's only" });
        var id = sent.Body.GetProperty("id").GetGuid();
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from item where owner_id = $1", w.Anna.Id));
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from item where owner_id = $1 or owner_id is null or created_by = $1", w.Ben.Id));

        var read = await ReadAsync(w);
        Assert.Contains("Anna's only", Titles(read.Body, "sub-anna"));
        Assert.DoesNotContain("Anna's only", Titles(read.Body, "sub-ben"));
        var page = await w.Kit.Client.SendAsync(w.Kit.Get("/items/" + id, w.Ben.Token));
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);

        // the same ref for Ben is not Anna's item shown to Ben: refused, nothing written
        var other = await SendAsync(w, new { sub = "sub-ben", @ref = "mine", title = "Ben tries" });
        Assert.Equal((HttpStatusCode.Conflict, "ref.taken"), (other.Status, other.Body.GetProperty("error").GetString()));
        Assert.DoesNotContain("Ben tries", other.Text);
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from item"));
        // and Ben's own task with another ref lands with Ben
        var bens = await SendAsync(w, new { sub = "sub-ben", @ref = "bens", title = "Ben's" });
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from item where id = $1 and owner_id = $2", bens.Body.GetProperty("id").GetGuid(), w.Ben.Id));
    }

    // ---- an app that only makes tasks (the scope "deliver", mail) ----

    [Fact]
    public async Task A_deliver_key_makes_tasks_for_every_person_of_the_hub_without_the_switch_and_opens_nothing_else()
    {
        await using var w = await StartAsync();
        var mail = await KeyAsync(w.Kit, "deliver");
        var annas = await TaskAsync(w.Kit, w.Anna.Id, "Anna's own");

        // Cleo has the switch off: calendar's key cannot reach her, the mail's key can
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(w, new { sub = "sub-cleo", @ref = "m-1", title = "From calendar" })).Status);
        var made = await SendAsync(w, new { sub = "sub-cleo", @ref = "mail-<a1@example.com>", title = "Answer the school", note = "from a mail" }, mail);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.True(made.Body.GetProperty("created").GetBoolean());
        var id = made.Body.GetProperty("id").GetGuid();
        Assert.Equal(1L, await CountAsync(w.Kit, "select count(*) from item where id = $1 and owner_id = $2 and area_id is null and title = 'Answer the school' and state = 'open'", id, w.Cleo.Id));

        // the same mail again is the same item
        var again = await SendAsync(w, new { sub = "sub-cleo", @ref = "mail-<a1@example.com>", title = "Answer the school" }, mail);
        Assert.Equal((HttpStatusCode.OK, id, false), (again.Status, again.Body.GetProperty("id").GetGuid(), again.Body.GetProperty("created").GetBoolean()));
        // an unknown person is a plain 404 (Dora, a local account, has no sub to name)
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(w, new { sub = "sub-nobody", @ref = "m-2", title = "Nope" }, mail)).Status);

        // nothing to read, nothing to report: the plannable read and progress stay calendar's
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReadAsync(w, key: mail)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ProgressAsync(w, annas, "-", "sub-anna", "done", key: mail)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(w, HttpMethod.Put, $"/api/v1/items/{id}/-/progress", mail, new { sub = "sub-cleo", state = "done" })).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(w, HttpMethod.Get, "/api/v1/items", mail)).Status);
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from completion"));
        Assert.Equal(2L, await CountAsync(w.Kit, "select count(*) from item"));
    }

    [Fact]
    public async Task The_same_ref_from_two_apps_is_two_items_and_a_key_without_deliver_or_plan_cannot_send()
    {
        await using var w = await StartAsync();
        var mail = await KeyAsync(w.Kit, "deliver");
        var onlyTools = await KeyAsync(w.Kit, "tools");
        var fromCalendar = await SendAsync(w, new { sub = "sub-anna", @ref = "same", title = "Calendar's" });
        var fromMail = await SendAsync(w, new { sub = "sub-anna", @ref = "same", title = "Mail's" }, mail);
        Assert.NotEqual(fromCalendar.Body.GetProperty("id").GetGuid(), fromMail.Body.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(w, new { sub = "sub-anna", @ref = "x", title = "Tools" }, onlyTools)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(w, new { sub = "sub-anna", @ref = "x", title = "Wrong" }, "cak_not-a-key-at-all")).Status);
        Assert.Equal(2L, await CountAsync(w.Kit, "select count(*) from item"));
    }

    [Fact]
    public async Task A_sent_task_with_a_wrong_field_is_a_bad_request_that_names_the_field_and_writes_nothing()
    {
        await using var w = await StartAsync();
        var long200 = new string('x', 201);
        var cases = new (object Body, string Field)[]
        {
            (new { sub = "sub-anna", @ref = "r", title = "   " }, "title"),
            (new { sub = "sub-anna", @ref = "r", title = long200 }, "title"),
            (new { sub = "sub-anna", @ref = "", title = "T" }, "ref"),
            (new { sub = "sub-anna", @ref = new string('r', 101), title = "T" }, "ref"),
            (new { sub = "", @ref = "r", title = "T" }, "sub"),
            (new { sub = "sub-anna", @ref = "r", title = "T", dueOn = "20.12.2026" }, "dueOn"),
            (new { sub = "sub-anna", @ref = "r", title = "T", dueTime = "9:30 am" }, "dueTime"),
            (new { sub = "sub-anna", @ref = "r", title = "T", dueTime = "25:00" }, "dueTime"),
            (new { sub = "sub-anna", @ref = "r", title = "T", minutes = 0 }, "minutes"),
            (new { sub = "sub-anna", @ref = "r", title = "T", minutes = 601 }, "minutes"),
            (new { sub = "sub-anna", @ref = "r", title = "T", note = new string('n', 2001) }, "note"),
        };
        foreach (var (body, field) in cases)
        {
            var r = await SendAsync(w, body);
            Assert.Equal(HttpStatusCode.BadRequest, r.Status);
            Assert.True(r.Body.GetProperty("fields").TryGetProperty(field, out _), $"{field}: {r.Text}");
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Kit.Client.SendAsync(Req(HttpMethod.Post, "/api/v1/items", w.Key, new { sub = "sub-anna", title = "No ref" }))).StatusCode);
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from item"));
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from delivered"));
    }

    [Fact]
    public async Task A_sent_task_is_refused_without_a_key_with_a_wrong_key_without_the_scope_and_with_a_session_cookie()
    {
        await using var w = await StartAsync();
        var onlyTools = await KeyAsync(w.Kit, "tools");
        var body = new { sub = "sub-anna", @ref = "r", title = "Guarded" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(w, body, key: onlyTools)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(w, HttpMethod.Post, "/api/v1/items", null, body)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(w, body, key: "cak_not-a-key-at-all")).Status);
        var cookie = Req(HttpMethod.Post, "/api/v1/items", null, body);
        cookie.Headers.Add("Cookie", w.Kit.Get("/", w.Anna.Token).Headers.GetValues("Cookie").Single());
        Assert.Equal(HttpStatusCode.Unauthorized, (await w.Kit.Client.SendAsync(cookie)).StatusCode);
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from item"));
    }

    [Fact]
    public async Task A_sent_task_shows_in_the_next_read_of_plannable_and_the_row_goes_with_the_item()
    {
        await using var w = await StartAsync();
        await AgeAsync(w.Kit);
        var cursor = (await ReadAsync(w)).Body.GetProperty("cursor").GetString()!;
        var sent = await SendAsync(w, new { sub = "sub-anna", @ref = "plan-me", title = "Plan me", minutes = 30 });
        var id = sent.Body.GetProperty("id").GetGuid();
        await AgeAsync(w.Kit);
        var read = await ReadAsync(w, cursor);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Contains("Plan me", Titles(read.Body, "sub-anna"));
        Assert.Equal(30, Person(read.Body, "sub-anna").GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id).GetProperty("minutes").GetInt32());

        await w.Kit.SqlAsync("delete from item where id = $1", id);
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from delivered"));
    }
}
