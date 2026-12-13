using System.Net;
using Npgsql;

namespace Todo.Tests;

/// <summary>
/// Faults of the writes review of 2026-12-13, each with the test that failed before its fix: a person an item is only shared with files nothing in bulk (writes-1); a rename checks the name against the
/// area's real owner (writes-2, pages-1); the kind change and old completions keep the state right (writes-3); a bulk move keeps "not before" before the due day (writes-7); a second tick of a done task writes
/// nothing (writes-8); a tick of a step locks the project first (writes-9).
/// </summary>
public class WriteFixesTests
{
    private static async Task<(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben)> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return (kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"));
    }

    private static async Task<Guid> AreaAsync(AppKit kit, Guid? owner, string name)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, $3)", id, owner, name);
        return id;
    }

    private static async Task<Guid> CompletionAsync(AppKit kit, Guid item, Guid person)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, entered_at, source) values ($1, $2, $3, current_date, now(), now(), 'tap')", id, item, person);
        return id;
    }

    [Fact]
    public async Task A_person_an_item_is_only_shared_with_cannot_file_it_in_bulk()
    {
        var (kit, anna, ben) = await StartAsync();
        await using var _ = kit;
        var annasArea = await AreaAsync(kit, anna.Id, "Annas corner");
        var bensArea = await AreaAsync(kit, ben.Id, "Bens corner");
        var item = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, area_id, title, due_on) values ($1, $2, $3, 'Annas private', current_date)", item, anna.Id, annasArea);
        await kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", item, ben.Id);

        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/items/bulk/area", ben.Token, ("id", item.ToString()), ("area", bensArea.ToString()))).StatusCode);
        Assert.Equal(annasArea, (Guid)(await kit.SqlAsync("select area_id from item where id = $1", item))!);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/items/bulk/area", ben.Token, ("id", item.ToString()), ("area", ""))).StatusCode);
        Assert.Equal(annasArea, (Guid)(await kit.SqlAsync("select area_id from item where id = $1", item))!);

        // the owner still files it
        var second = await AreaAsync(kit, anna.Id, "Annas other");
        await kit.PostAsync("/items/bulk/area", anna.Token, ("id", item.ToString()), ("area", second.ToString()));
        Assert.Equal(second, (Guid)(await kit.SqlAsync("select area_id from item where id = $1", item))!);
    }

    [Fact]
    public async Task A_rename_checks_the_name_against_the_areas_real_owner()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var kitchen = await AreaAsync(kit, null, "Kitchen");
        var garden = await AreaAsync(kit, null, "Garden");
        var house = await AreaAsync(kit, null, "House");
        await AreaAsync(kit, anna.Id, "Home");

        // a household name that exists is a field error, not a server error, and nothing changes
        var clash = await kit.PostAsync($"/settings/areas/{garden}", anna.Token, ("name", "Kitchen"), ("icon", "home"));
        Assert.NotEqual(HttpStatusCode.InternalServerError, clash.StatusCode);
        Assert.NotEqual(HttpStatusCode.SeeOther, clash.StatusCode);
        Assert.Equal("Garden", await kit.SqlAsync("select name from area where id = $1", garden));
        Assert.Equal("Kitchen", await kit.SqlAsync("select name from area where id = $1", kitchen));

        // a household area may take the name of a private area of the person
        var ok = await kit.PostAsync($"/settings/areas/{house}", anna.Token, ("name", "Home"), ("icon", "home"));
        Assert.Equal(HttpStatusCode.SeeOther, ok.StatusCode);
        Assert.Equal("Home", await kit.SqlAsync("select name from area where id = $1", house));
    }

    [Fact]
    public async Task Old_completions_never_close_an_open_task_and_a_done_task_made_a_chore_is_open()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        // a chore turned into a task: it is open, with old completions; removing one must not close it
        var once = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on, state) values ($1, $2, 'Was a chore', current_date, 'open')", once, anna.Id);
        var first = await CompletionAsync(kit, once, anna.Id);
        await CompletionAsync(kit, once, anna.Id);
        await CompletionAsync(kit, once, anna.Id);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/completions/{first}/remove", anna.Token, ("next", "/"))).StatusCode);
        Assert.Equal("open", await kit.SqlAsync("select state from item where id = $1", once));

        // a done task made a chore is open
        var done = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on, state) values ($1, $2, 'Was a task', current_date, 'done')", done, anna.Id);
        await CompletionAsync(kit, done, anna.Id);
        var version = (int)(await kit.SqlAsync("select version from item where id = $1", done))!;
        var edit = await kit.PostAsync($"/items/{done}/edit", anna.Token, ("title", "Was a task"), ("whose", "mine"), ("comes", "every"), ("n", "3"), ("unit", "day"), ("area", ""), ("version", version.ToString()), ("priority", "2"));
        Assert.Equal(HttpStatusCode.SeeOther, edit.StatusCode);
        Assert.NotNull(await kit.SqlAsync("select rule_kind from item where id = $1", done));
        Assert.Equal("open", await kit.SqlAsync("select state from item where id = $1", done));
    }

    [Fact]
    public async Task A_bulk_move_keeps_not_before_before_the_due_day()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var item = Guid.CreateVersion7();
        var plain = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on, not_before) values ($1, $2, 'Planned', current_date + 5, current_date + 4)", item, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'No not-before', current_date + 5)", plain, anna.Id);
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1).ToString("yyyy-MM-dd");
        await kit.PostAsync("/items/bulk/move", anna.Token, ("id", item.ToString()), ("id", plain.ToString()), ("day", day));
        Assert.Equal(DBNull.Value, await kit.SqlAsync("select not_before from item where id = $1", plain));
        Assert.Equal(true, await kit.SqlAsync("select not_before <= due_on and due_on = $2::date from item where id = $1", item, day));
    }

    [Fact]
    public async Task A_second_tick_of_a_done_task_writes_no_second_completion()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var item = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Once', current_date)", item, anna.Id);
        var cid = Guid.CreateVersion7().ToString();
        await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", cid), ("next", "/"));
        await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", cid), ("next", "/"));                                  // the same post twice: still one
        await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));      // a stale page with a new id
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd");
        await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("on", yesterday), ("next", "/"));   // an earlier day is refused too
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from completion where item_id = $1", item));
    }

    [Fact]
    public async Task A_tick_of_a_step_waits_for_the_project_before_it_locks_the_step()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var project = Guid.CreateVersion7();
        var step = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, holds, due_on) values ($1, $2, 'Project', 'project', current_date)", project, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'Step', 1)", step, anna.Id, project);

        await using var other = await kit.OpenAsync();
        await using var tx = await other.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("select 1 from item where id = $1 for update", other, tx) { Parameters = { new() { Value = project } } }) await hold.ExecuteScalarAsync();
        var tick = kit.PostAsync($"/items/{step}/done", anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        for (var k = 0; k < 100 && (long)(await kit.SqlAsync("select count(*) from pg_locks where not granted"))! == 0; k++) await Task.Delay(100);
        Assert.False(tick.IsCompleted);                                                                                       // it waits for the project ...
        await using (var probe = new NpgsqlCommand("select 1 from item where id = $1 for update nowait", other, tx) { Parameters = { new() { Value = step } } })
            Assert.Equal(1, await probe.ExecuteScalarAsync());                                                                // ... and has not locked the step yet
        await tx.CommitAsync();
        Assert.Equal(HttpStatusCode.SeeOther, (await tick).StatusCode);
    }
}
