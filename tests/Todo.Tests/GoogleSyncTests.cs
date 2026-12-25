using Base.Accounts;
using Base.Core;
using Base.Service;
using Todo.Google;
using Todo.Services;

namespace Todo.Tests;

/// <summary>
/// The sync itself against a real PostgreSQL and the stand-in (docs/GOOGLE-SYNC.md, sections 1 to 3): what comes in and goes out, no echo, ticks both ways, a repeating chore, conflicts, deletes with their Undo,
/// what never leaves Todo, the bounds and the back-off.
/// </summary>
public class GoogleSyncTests
{
    private const string Acc = "acc-anna";

    /// <summary>Anna, connected with one Google list "Groceries", linked to a new private area.</summary>
    private static async Task<(GoogleWorld W, Guid Area, StandList List)> LinkedAsync()
    {
        var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Groceries")).Ok);
        var area = await w.LinkAsync(w.Anna, "Groceries");
        return (w, area, w.ListOf(Acc, "Groceries"));
    }

    private static Task<object?> ItemOf(GoogleWorld w, Guid id, string column) => w.Kit.SqlAsync($"select {column} from item where id = $1", id);

    // ---- in ----

    [Fact]
    public async Task A_google_task_becomes_a_private_item_in_the_linked_area()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        w.Stand.Add(list, "Milk", due: "2026-12-05T00:00:00.000Z", notes: "2 litres");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from item where owner_id = $1 and area_id = $2 and title = 'Milk' and note = '2 litres' and due_on = '2026-12-05' and state = 'open'", w.Anna.Id, area));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link"));
        Assert.Equal(0, w.Stand.Writes());                                                  // a pull writes nothing at Google
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));          // and queues nothing: the sync's own writes skip the trigger
    }

    [Fact]
    public async Task A_second_pull_with_nothing_changed_writes_nothing_on_either_side_no_echo()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        w.Stand.Add(list, "Milk");
        await w.RunSyncAsync(w.Anna.Id);
        var item = (Guid)(await w.Kit.SqlAsync("select id from item where title = 'Milk'"))!;
        var version = await ItemOf(w, item, "version");
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(version, await ItemOf(w, item, "version"));
        Assert.Equal(0, w.Stand.Writes());
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_log where kind = 'conflict'"));
        GC.KeepAlive(area);
    }

    [Fact]
    public async Task Subtasks_come_in_as_children_of_their_parent()
    {
        var (w, _, list) = await LinkedAsync();
        await using var _ = w;
        var parent = w.Stand.Add(list, "Party");
        w.Stand.Add(list, "Balloons", parent: parent.Id);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from item c join item p on p.id = c.parent_id where c.title = 'Balloons' and p.title = 'Party' and p.holds = 'checklist'"));
    }

    [Fact]
    public async Task A_big_list_is_read_over_several_runs_and_ends_fully_imported()
    {
        var (w, _, list) = await LinkedAsync();
        await using var _ = w;
        for (var i = 0; i < 1001; i++) w.Stand.Add(list, "t" + i);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1000, await w.CountAsync("select count(*) from item where owner_id = $1", w.Anna.Id));                    // ten pages of a hundred
        Assert.Equal("catching_up", await w.ScalarAsync<string>("select state from google_list"));
        Assert.False(await w.ScalarAsync<bool>("select cursor is not null from google_list"));                                    // the cursor moves only when the scan is complete
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1001, await w.CountAsync("select count(*) from item where owner_id = $1", w.Anna.Id));
        Assert.Equal(1001, await w.CountAsync("select count(distinct title) from item where owner_id = $1", w.Anna.Id));        // none twice
        Assert.Equal("ok", await w.ScalarAsync<string>("select state from google_list"));
        Assert.True(await w.ScalarAsync<bool>("select cursor is not null from google_list"));
        Assert.Null(await w.ScalarAsync<string>("select resume_token from google_list"));
        Assert.Equal(0, w.Stand.Writes());
    }

    [Fact]
    public async Task A_task_that_cannot_be_read_holds_the_cursor_for_a_few_runs_and_then_lets_go()
    {
        var (w, _, list) = await LinkedAsync();
        await using var _ = w;
        w.Stand.Add(list, "Good");
        w.Stand.Add(list, "Broken").Broken = true;
        for (var i = 0; i < 3; i++) await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from item where title = 'Good'"));
        Assert.False(await w.ScalarAsync<bool>("select cursor is not null from google_list"));                                    // it waits: the task is looked at again
        Assert.Equal(3, await w.CountAsync("select skip_runs::bigint from google_list"));
        for (var i = 0; i < 3; i++) await w.RunSyncAsync(w.Anna.Id);
        Assert.True(await w.ScalarAsync<bool>("select cursor is not null from google_list"));                                 // bounded: it goes on
        Assert.Equal(1, await w.CountAsync("select count(*) from item where title = 'Good'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_log where detail like '%Broken%'"));                    // no text in the log
    }

    [Fact]
    public async Task A_list_deleted_in_google_is_marked_gone_and_the_other_lists_go_on()
    {
        var w = await GoogleWorld.StartAsync();
        await using var _ = w;
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Groceries", "Errands")).Ok);
        await w.LinkAsync(w.Anna, "Groceries");
        await w.LinkAsync(w.Anna, "Errands");
        w.Stand.Accounts[Acc].Remove(w.ListOf(Acc, "Groceries"));                                                               // Groceries is deleted at Google
        w.Stand.Add(w.ListOf(Acc, "Errands"), "Buy stamps");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("gone", await w.ScalarAsync<string>("select state from google_list where title = 'Groceries'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where title = 'Buy stamps'"));                            // the other list was read
        Assert.Equal(0, (await w.SyncRowAsync(w.Anna.Id))!.FailStreak);                                             // no back-off for the person
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'error'"));
    }

    [Fact]
    public async Task A_stale_access_token_is_refreshed_once_and_the_run_goes_on()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        foreach (var t in w.OAuth.Access.Keys.ToList()) w.OAuth.Revoked.Add(t);                                                 // only the short-lived token is dead, the grant lives
        await w.ItemAsync(w.Anna.Id, area, "Still goes");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("connected", (await w.Svc<OutsideStore>().ViewAsync(w.Anna.Id, GoogleProvider.Name)).State);
        Assert.Equal("Still goes", Assert.Single(list.Tasks).Title);
    }

    // ---- out ----

    [Fact]
    public async Task A_todo_item_is_inserted_then_patched_and_its_own_push_does_not_come_back()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        await w.Kit.SqlAsync("update google_sync set next_sync_at = now() + interval '1 hour'");
        var item = await w.ItemAsync(w.Anna.Id, area, "Bread", "2026-12-06");
        Assert.Equal(1, await w.CountAsync("select count(*) from google_outbox where op = 'upsert'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_sync where next_sync_at <= now() + interval '1 minute'"));     // a queued look brings the next run forward
        await w.RunSyncAsync(w.Anna.Id);
        var task = Assert.Single(list.Tasks);
        Assert.Equal("Bread", task.Title);
        Assert.Equal("2026-12-06T00:00:00.000Z", task.Due);
        Assert.Equal(1, w.Stand.Writes());
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link where item_id = $1", item));

        await w.Kit.SqlAsync("update item set title = 'Rye bread', version = version + 1, updated_at = now() where id = $1", item);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Rye bread", task.Title);
        Assert.Equal(2, w.Stand.Writes());                                                                                      // a patch, not a second insert
        var version = await ItemOf(w, item, "version");
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(2, w.Stand.Writes());                                                                                      // Google's own bump of `updated` is not a change
        Assert.Equal(version, await ItemOf(w, item, "version"));
        Assert.Single(list.Tasks);
    }

    [Fact]
    public async Task An_item_that_becomes_the_households_while_its_insert_is_out_does_not_leave_its_title_in_google()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Private title");
        w.Stand.OnInsert = () => w.Kit.SqlAsync("update item set owner_id = null, area_id = null where id = $1", item).GetAwaiter().GetResult();
        await w.RunSyncAsync(w.Anna.Id);                                                                                         // the task was made, then the item changed
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_outbox where op = 'delete'"));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.True(list.Tasks.Single().Deleted);
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", item));
        Assert.Equal(0, await w.CountAsync("select count(*) from item where title = 'Private title' and owner_id is not null"));
    }

    [Fact]
    public async Task What_never_leaves_todo_stays_in_todo()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        // a household item, an item with no area, a private item in an area that is not linked, and another person's item: none of them is sent
        var household = await w.ItemAsync(null, null, "Household thing");
        await w.ItemAsync(w.Anna.Id, null, "No area");
        var other = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Other')", other, w.Anna.Id);
        await w.ItemAsync(w.Anna.Id, other, "Unlinked area");
        var bens = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Bens')", bens, w.Ben.Id);
        await w.ItemAsync(w.Ben.Id, bens, "Ben's thing");
        await w.ItemAsync(w.Anna.Id, area, "Sent");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Sent", Assert.Single(list.Tasks).Title);
        // a note goes (it is the task's text), the completion history does not: nothing but the four fields is in a task's body
        Assert.Single(w.Stand.Calls, c => c.Method == "POST" && c.Path.Contains("/tasks"));
        // made the household's, a sent item leaves Google again and stays in Todo
        var sent = (Guid)(await w.Kit.SqlAsync("select id from item where title = 'Sent'"))!;
        await w.Kit.SqlAsync("update item set owner_id = null, area_id = null where id = $1", sent);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.True(list.Tasks.Single().Deleted);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link"));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", sent));
        GC.KeepAlive(household);
    }

    [Fact]
    public async Task Another_persons_sync_never_touches_this_persons_lists()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        Assert.True((await w.ConnectAsync(w.Ben, "acc-ben", "Mine")).Ok);
        var benArea = await w.LinkAsync(w.Ben, "Mine");
        await w.ItemAsync(w.Ben.Id, benArea, "Ben's");
        await w.ItemAsync(w.Anna.Id, area, "Anna's");
        await w.RunSyncAsync(w.Ben.Id);
        Assert.Empty(list.Tasks);
        Assert.Equal("Ben's", Assert.Single(w.ListOf("acc-ben", "Mine").Tasks).Title);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Anna's", Assert.Single(list.Tasks).Title);
    }

    // ---- ticks ----

    [Fact]
    public async Task A_one_off_item_is_ticked_and_opened_again_from_either_side()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Call");
        await w.RunSyncAsync(w.Anna.Id);
        var task = list.Tasks.Single();

        // ticked in Todo (the service the page calls)
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<Complete>(), new CompleteInput(item, Guid.CreateVersion7(), null))).Ok);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("completed", task.Status);

        // opened again in Google: the completion goes to the trash (ten minutes to take it back), the item is open
        task.Status = "needsAction"; task.Completed = null; w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("open", await ItemOf(w, item, "state"));
        Assert.Equal(0, await w.CountAsync("select count(*) from completion where item_id = $1", item));
        Assert.Equal(1, await w.CountAsync("select count(*) from completion_trash where item_id = $1", item));

        // ticked in Google: a completion with the source google
        task.Status = "completed"; task.Completed = w.Stand.Now(); w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("done", await ItemOf(w, item, "state"));
        Assert.Equal(1, await w.CountAsync("select count(*) from completion where item_id = $1 and source = 'google' and done_by = $2", item, w.Anna.Id));
    }

    [Fact]
    public async Task A_chore_appears_as_one_open_task_whose_day_is_the_next_due_day_and_comes_back_when_ticked_in_google()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var chore = await w.ChoreAsync(w.Anna.Id, area, "Clean the bathroom");
        await w.RunSyncAsync(w.Anna.Id);
        var task = list.Tasks.Single();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        Assert.Equal("needsAction", task.Status);
        Assert.Equal(today.ToString("yyyy-MM-dd") + "T00:00:00.000Z", task.Due);

        // ticked in Todo: the task stays open and its day moves a week on (no completed copy is left behind)
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<Complete>(), new CompleteInput(chore, Guid.CreateVersion7(), null))).Ok);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("needsAction", task.Status);
        var afterOne = task.Due;
        Assert.NotEqual(today.ToString("yyyy-MM-dd") + "T00:00:00.000Z", afterOne);
        Assert.Single(list.Tasks);

        // ticked in Google: a completion in Todo, and the task is re-opened with the next day in the same sync
        task.Status = "completed"; task.Completed = w.Stand.Now(); w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from completion where item_id = $1 and source = 'google'", chore));
        Assert.Equal("needsAction", task.Status);
        Assert.Null(task.Completed);
        Assert.Single(list.Tasks);
        // and a second sync leaves it alone: the tick is not counted twice
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from completion where item_id = $1 and source = 'google'", chore));
    }

    [Fact]
    public async Task A_chores_day_changed_in_google_is_put_back_and_logged_but_its_title_is_taken()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var chore = await w.ChoreAsync(w.Anna.Id, area, "Water the plants");
        await w.RunSyncAsync(w.Anna.Id);
        var task = list.Tasks.Single();
        var due = task.Due;
        task.Due = "2027-03-01T00:00:00.000Z"; task.Title = "Water all the plants"; w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(due, task.Due);                                                                                            // Todo owns the schedule
        Assert.Equal("Water all the plants", await ItemOf(w, chore, "title"));                                                  // the title came in
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'skipped'"));
    }

    // ---- conflicts ----

    [Fact]
    public async Task When_both_sides_changed_the_newer_wins_and_a_line_says_so()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Plan");
        await w.RunSyncAsync(w.Anna.Id);
        var task = list.Tasks.Single();

        // Google is newer
        await w.Kit.SqlAsync("update item set title = 'Todo says', updated_at = now() - interval '1 hour' where id = $1", item);
        task.Title = "Google says"; w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Google says", await ItemOf(w, item, "title"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'conflict' and detail like '%Google''s change was newer%'"));

        // Todo is newer
        await w.Kit.SqlAsync("update item set title = 'Todo again', updated_at = now() + interval '1 hour' where id = $1", item);
        task.Title = "Google again"; w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Todo again", task.Title);
        Assert.Equal("Todo again", await ItemOf(w, item, "title"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'conflict' and detail like '%To-Do''s change was newer%'"));
        // the log holds ids and words, never a title
        Assert.Equal(0, await w.CountAsync("select count(*) from google_log where detail like '%says%' or detail like '%again%'"));
    }

    // ---- deletes ----

    [Fact]
    public async Task Deleting_an_item_in_todo_deletes_its_task()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Old");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Single(list.Tasks, t => !t.Deleted);
        await w.Kit.SqlAsync("delete from item where id = $1", item);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_outbox where op = 'delete'"));                          // kept without the item
        await w.RunSyncAsync(w.Anna.Id);
        Assert.DoesNotContain(list.Tasks, t => !t.Deleted);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));
    }

    [Fact]
    public async Task A_task_deleted_in_google_removes_the_item_with_an_undo_and_the_undo_sends_it_again()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Gone soon");
        await w.RunSyncAsync(w.Anna.Id);
        var done = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date, now(), 'tap')", done, item, w.Anna.Id);
        var task = list.Tasks.Single();
        task.Deleted = true; w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("dropped", await ItemOf(w, item, "state"));                                                                // not deleted: removed, history kept
        Assert.Equal(1, await w.CountAsync("select count(*) from completion where item_id = $1", item));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'removed'"));
        Assert.Single((await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Removed);

        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<RestoreSyncRemoval>(), item)).Ok);
        Assert.Equal("done", await ItemOf(w, item, "state"));                                                                   // it was ticked once
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Single(list.Tasks, t => !t.Deleted);                                                                       // sent again as a new task
        // someone else cannot restore it; an item that is not removed cannot be restored
        Assert.Equal(404, (await w.RunAsync(w.Ben.Token, w.Svc<RestoreSyncRemoval>(), item)).Error!.Status);
        Assert.Equal(404, (await w.RunAsync(w.Anna.Token, w.Svc<RestoreSyncRemoval>(), item)).Error!.Status);
    }

    [Fact]
    public async Task A_removed_item_older_than_30_days_without_history_is_deleted_and_one_with_history_stays()
    {
        var (w, area, _) = await LinkedAsync();
        await using var _ = w;
        var bare = await w.ItemAsync(w.Anna.Id, area, "Bare", state: "dropped");
        var kept = await w.ItemAsync(w.Anna.Id, area, "Kept", state: "dropped");
        await w.Kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date, now(), 'tap')", Guid.CreateVersion7(), kept, w.Anna.Id);
        await w.Kit.SqlAsync("update item set removed_by_sync_at = now() - interval '31 days' where id in ($1, $2)", bare, kept);
        await w.Svc<GoogleSyncWorker>().RoundAsync(default);
        Assert.Equal(0, await w.CountAsync("select count(*) from item where id = $1", bare));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where id = $1", kept));
    }

    [Fact]
    public async Task A_task_hidden_by_clear_completed_closes_the_link_and_leaves_the_item_alone()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Done long ago");
        await w.RunSyncAsync(w.Anna.Id);
        var task = list.Tasks.Single();
        task.Status = "completed"; task.Completed = w.Stand.Now(); task.Hidden = true; w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("open", await ItemOf(w, item, "state"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link where item_id = $1 and closed_at is not null", item));
        // nothing is written for it any more
        await w.Kit.SqlAsync("update item set title = 'Changed', updated_at = now() where id = $1", item);
        var writes = w.Stand.Writes();
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(writes, w.Stand.Writes());
    }

    [Fact]
    public async Task A_tick_in_todo_does_not_cut_a_long_google_note_or_title()
    {
        var (w, _, list) = await LinkedAsync();
        await using var _ = w;
        var task = w.Stand.Add(list, new string('t', 300), notes: new string('n', 5000));
        await w.RunSyncAsync(w.Anna.Id);                                                                                         // read cut to 200 and 2000 characters
        var item = (Guid)(await w.Kit.SqlAsync("select id from item where owner_id = $1", w.Anna.Id))!;
        Assert.Equal(2000, ((string)(await ItemOf(w, item, "note"))!).Length);
        await w.Kit.SqlAsync("update item set state = 'done', updated_at = now() where id = $1", item);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("completed", task.Status);                                                                                  // the tick went out
        Assert.Equal(5000, task.Notes.Length);                                                                                   // and the text Todo did not change stayed whole
        Assert.Equal(300, task.Title.Length);
    }

    [Fact]
    public async Task An_item_in_the_bin_is_not_sent_when_its_area_is_linked_or_while_its_insert_is_out()
    {
        var w = await GoogleWorld.StartAsync();
        await using var _ = w;
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Groceries")).Ok);
        var list = w.ListOf(Acc, "Groceries");
        var area = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Mine')", area, w.Anna.Id);
        await w.ItemAsync(w.Anna.Id, area, "Live");
        var binned = await w.ItemAsync(w.Anna.Id, area, "Deleted last week");
        await w.Kit.SqlAsync("update item set deleted_at = now() where id = $1", binned);
        await w.LinkAsync(w.Anna, "Groceries", area);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Live", Assert.Single(list.Tasks).Title);                                                                   // the binned item did not go to Google
        // second way: the item goes into the bin while its insert is out; the task must not stay
        var late = await w.ItemAsync(w.Anna.Id, area, "Binned meanwhile");
        w.Stand.OnInsert = () => w.Kit.SqlAsync("update item set deleted_at = now() where id = $1", late).GetAwaiter().GetResult();
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link where item_id = $1", late));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Live", Assert.Single(list.Tasks, t => !t.Deleted).Title);
    }

    [Fact]
    public async Task An_account_with_more_than_a_hundred_lists_keeps_every_list_and_marks_none_gone()
    {
        var w = await GoogleWorld.StartAsync();
        await using var _ = w;
        Assert.True((await w.ConnectAsync(w.Anna, Acc, Enumerable.Range(0, 130).Select(n => "L" + n).ToArray())).Ok);
        Assert.Equal(130, await w.CountAsync("select count(*) from google_list where user_id = $1", w.Anna.Id));
        await w.LinkAsync(w.Anna, "L125");                                                                                       // beyond the first hundred
        w.Stand.List(Acc, "Another");
        await w.RunAsync(w.Anna.Token, w.Svc<RefreshGoogleLists>(), new None());
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list where state = 'gone'"));
        Assert.Equal("ok", await w.ScalarAsync<string>("select state from google_list where title = 'L125'"));
    }

    [Fact]
    public async Task A_restored_line_whose_parent_has_no_task_ends_its_push_and_is_not_pending_for_ever()
    {
        var (w, _, list) = await LinkedAsync();
        await using var _ = w;
        var parent = w.Stand.Add(list, "Party");
        var line = w.Stand.Add(list, "Balloons", parent: parent.Id);
        await w.RunSyncAsync(w.Anna.Id);
        parent.Deleted = true; w.Stand.Touch(parent); line.Deleted = true; w.Stand.Touch(line);
        await w.RunSyncAsync(w.Anna.Id);                                                                                         // both removed, each with its Undo
        var lineItem = (Guid)(await w.Kit.SqlAsync("select id from item where title = 'Balloons'"))!;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<RestoreSyncRemoval>(), lineItem)).Ok);                                 // only the line comes back
        Assert.Equal(1, await w.CountAsync("select count(*) from google_outbox"));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));                                               // no row that is read again and counted for ever
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'skipped'"));
        Assert.DoesNotContain(list.Tasks, t => !t.Deleted);                                                                      // and no task made for it
    }

    [Fact]
    public async Task A_task_that_is_over_the_limit_is_told_once_not_at_every_run()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var listId = (Guid)(await w.Kit.SqlAsync("select id from google_list where title = 'Groceries'"))!;
        await w.Kit.SqlAsync("insert into item (id, owner_id, area_id, title) select gen_random_uuid(), $1, $2, 'x' || n from generate_series(1, 2000) n", w.Anna.Id, area);
        await w.Kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) select id, $1, $2, 'g' || row_number() over (), 'h' from item where owner_id = $1", w.Anna.Id, listId);
        await w.Kit.SqlAsync("delete from google_outbox");
        w.Stand.Add(list, "One too many");
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where kind = 'skipped'"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_skipped"));
        // deleted at Google: the mark goes
        var task = list.Tasks.Single();
        task.Deleted = true; w.Stand.Touch(task);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_skipped"));
    }

    [Fact]
    public async Task A_link_without_hashes_learns_them_at_the_first_pull_and_a_tick_does_not_cut_the_note()
    {
        var (w, _, list) = await LinkedAsync();
        await using var _ = w;
        var task = w.Stand.Add(list, "Long", notes: new string('n', 5000));
        await w.RunSyncAsync(w.Anna.Id);
        // a link made before the hashes existed: none, and the migration reset the cursor
        await w.Kit.SqlAsync("update google_link set title_hash = null, note_hash = null");
        await w.Kit.SqlAsync("update google_list set cursor = null");
        var item = (Guid)(await w.Kit.SqlAsync("select id from item where owner_id = $1", w.Anna.Id))!;
        await w.Kit.SqlAsync("update item set state = 'done', updated_at = now() where id = $1", item);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("completed", task.Status);
        Assert.Equal(5000, task.Notes.Length);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link where title_hash is not null and note_hash is not null"));
    }

    [Fact]
    public async Task Google_changed_the_title_and_todo_ticked_later_so_todo_ends_with_googles_title_and_google_keeps_it()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Old title");
        await w.RunSyncAsync(w.Anna.Id);
        var task = list.Tasks.Single();
        task.Title = "Google title"; w.Stand.Touch(task);
        await Task.Delay(20);
        await w.Kit.SqlAsync("update item set state = 'done', updated_at = now() where id = $1", item);
        await w.RunSyncAsync(w.Anna.Id);                                                                                         // both changed, Todo is newer: its tick is sent, its old title is not
        await w.RunSyncAsync(w.Anna.Id);                                                                                         // the pull takes Google's title into the item
        Assert.Equal("Google title", task.Title);
        Assert.Equal("completed", task.Status);
        Assert.Equal("Google title", await ItemOf(w, item, "title"));
        Assert.Equal("done", await ItemOf(w, item, "state"));
    }

    [Fact]
    public async Task A_list_answer_that_hits_the_page_cap_marks_nothing_gone()
    {
        var w = await GoogleWorld.StartAsync();
        await using var _ = w;
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Keep")).Ok);
        await w.LinkAsync(w.Anna, "Keep");
        var lists = w.Stand.Accounts[Acc];
        var keep = lists.Single(l => l.Title == "Keep");
        lists.Remove(keep);
        for (var n = 0; n < GoogleClient.MaxListPages * GoogleClient.PageSize + 50; n++) lists.Add(new StandList { Id = "bulk-" + n, Title = "B" + n });
        lists.Add(keep);                                                                                                         // beyond the pages the client reads
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<RefreshGoogleLists>(), new None())).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list where state = 'gone'"));
        Assert.Equal("ok", await w.ScalarAsync<string>("select state from google_list where title = 'Keep'"));
    }

    [Fact]
    public async Task The_pair_of_an_item_in_the_bin_survives_a_new_link_and_its_task_is_not_taken_as_new()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Binned later");
        await w.RunSyncAsync(w.Anna.Id);
        var groceries = (Guid)(await w.Kit.SqlAsync("select id from google_list where title = 'Groceries'"))!;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<UnlinkGoogleList>(), groceries)).Ok);
        await w.Kit.SqlAsync("update item set deleted_at = now() where id = $1", item);
        await w.LinkAsync(w.Anna, "Groceries", area);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_unlinked where item_id = $1", item));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where owner_id = $1", w.Anna.Id));                       // no second item for its task
        Assert.Single(list.Tasks, t => !t.Deleted);
    }

    // ---- links ----

    [Fact]
    public async Task Deleting_a_linked_area_only_ends_the_link_and_deletes_no_task_at_Google()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        await w.ItemAsync(w.Anna.Id, area, "One");
        await w.ItemAsync(w.Anna.Id, area, "Two");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(2, list.Tasks.Count(t => !t.Deleted));
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DeleteArea>(), area)).Ok);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox where op = 'delete'"));
        Assert.Equal(2, list.Tasks.Count(t => !t.Deleted));                                                                      // the tasks stay at Google
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list where chosen"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link"));
        Assert.Equal(2, await w.CountAsync("select count(*) from item where owner_id = $1 and area_id is null", w.Anna.Id));    // the items stay, without an area
    }


    [Fact]
    public async Task Unlinking_and_linking_the_same_list_to_the_same_area_again_makes_nothing_twice()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        await w.ItemAsync(w.Anna.Id, area, "Mine");
        w.Stand.Add(list, "Theirs");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(2, await w.CountAsync("select count(*) from google_link"));
        var groceries = (Guid)(await w.Kit.SqlAsync("select id from google_list where title = 'Groceries'"))!;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<UnlinkGoogleList>(), groceries)).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link"));
        await w.LinkAsync(w.Anna, "Groceries", area);
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(2, await w.CountAsync("select count(*) from item where owner_id = $1", w.Anna.Id));                       // no second item for "Theirs"
        Assert.Equal(2, list.Tasks.Count(t => !t.Deleted));                                                                      // no second task for "Mine"
        Assert.Equal(2, await w.CountAsync("select count(*) from google_link"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_unlinked"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_a_disconnect_the_same_account_finds_the_area_of_the_list_again_and_nothing_is_made_twice(bool byThePage)
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var mine = await w.ItemAsync(w.Anna.Id, area, "Mine");
        w.Stand.Add(list, "Theirs");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(2, await w.CountAsync("select count(*) from google_link"));

        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectGoogle>(), new None())).Ok);
        Assert.Equal(0, await w.CountAsync("select (select count(*) from google_link) + (select count(*) from google_list)"));
        await w.Kit.SqlAsync("update item set title = 'Mine, changed while apart' where id = $1", mine);
        Assert.True((await w.ConnectAsync(w.Anna, Acc)).Ok);
        var again = Assert.Single((await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Lists, l => l.Title == "Groceries");
        Assert.Equal(area, again.OldAreaId);
        if (byThePage)
        {
            var html = await (await w.Http.SendAsync(w.Kit.Get("/settings/google?link=" + again.Id.ToString("D"), w.Anna.Token))).Content.ReadAsStringAsync();
            Assert.Matches("name=\"mode\" value=\"mine\"[^>]* checked", html);                                                       // the old area is chosen already
            Assert.Matches("value=\"" + area.ToString("D") + "\" selected", html);
            Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<LinkGoogleList>(), new LinkInput(again.Id, area))).Ok);
        }
        else Assert.Equal(area, await w.LinkAsync(w.Anna, "Groceries"));                                                       // no area named: the old one
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from area where owner_id = $1", w.Anna.Id));
        Assert.Equal(2, await w.CountAsync("select count(*) from item where owner_id = $1", w.Anna.Id));
        Assert.Equal(["Mine, changed while apart", "Theirs"], list.Tasks.Where(t => !t.Deleted).Select(t => t.Title).Order());
    }

    [Fact]
    public async Task An_empty_area_a_link_made_is_taken_up_again_and_a_full_one_of_the_same_name_is_not()
    {
        var (w, area, _) = await LinkedAsync();
        await using var __ = w;
        var name = await w.ScalarAsync<string>("select name from area where id = $1", area);
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<DisconnectGoogle>(), new None())).Ok);
        Assert.True((await w.ConnectAsync(w.Anna, Acc)).Ok);
        async Task<Guid?> OldAsync() => (await w.RunAsync(w.Anna.Token, w.Svc<ReadGoogleCard>(), new None())).Value.Lists.Single(l => l.Title == "Groceries").OldAreaId;
        Assert.Equal(name == "Groceries" || name == "Groceries (Google)" ? area : null, await OldAsync());
        await w.Kit.SqlAsync("update area set name = 'Groceries' where id = $1", area);
        Assert.Equal(area, await OldAsync());
        await w.ItemAsync(w.Anna.Id, area, "Never at Google");                                                                 // a name alone does not send a full area out
        Assert.Null(await OldAsync());
    }

    [Fact]
    public async Task A_delete_that_waits_when_the_list_is_unlinked_still_runs_and_the_task_does_not_come_back()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var item = await w.ItemAsync(w.Anna.Id, area, "Old");
        await w.RunSyncAsync(w.Anna.Id);
        await w.Kit.SqlAsync("delete from item where id = $1", item);                                                            // a delete is queued for its task
        var groceries = (Guid)(await w.Kit.SqlAsync("select id from google_list where title = 'Groceries'"))!;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<UnlinkGoogleList>(), groceries)).Ok);
        await w.LinkAsync(w.Anna, "Groceries", area);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.DoesNotContain(list.Tasks, t => !t.Deleted);
        Assert.Equal(0, await w.CountAsync("select count(*) from item where owner_id = $1", w.Anna.Id));                       // "Old" did not come back as a new item
    }

    [Fact]
    public async Task Only_ones_own_private_unlinked_area_can_be_linked_and_an_unlink_deletes_nothing()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        w.Stand.List(Acc, "Errands");
        await w.RunAsync(w.Anna.Token, w.Svc<RefreshGoogleLists>(), new None());
        var errands = (Guid)(await w.Kit.SqlAsync("select id from google_list where title = 'Errands'"))!;
        var household = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Household area')", household);
        var bens = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Bens')", bens, w.Ben.Id);
        Assert.Equal("google.area", (await w.RunAsync(w.Anna.Token, w.Svc<LinkGoogleList>(), new LinkInput(errands, household))).Error!.Code);
        Assert.Equal("google.area", (await w.RunAsync(w.Anna.Token, w.Svc<LinkGoogleList>(), new LinkInput(errands, bens))).Error!.Code);
        Assert.Equal("google.area_linked", (await w.RunAsync(w.Anna.Token, w.Svc<LinkGoogleList>(), new LinkInput(errands, area))).Error!.Code);
        // another person's list is not found
        var theirs = (Guid)(await w.Kit.SqlAsync("select id from google_list where title = 'Groceries'"))!;
        Assert.Equal(404, (await w.RunAsync(w.Ben.Token, w.Svc<LinkGoogleList>(), new LinkInput(theirs, null))).Error!.Status);

        await w.ItemAsync(w.Anna.Id, area, "Stays");
        await w.RunSyncAsync(w.Anna.Id);
        var groceries = (Guid)(await w.Kit.SqlAsync("select id from google_list where title = 'Groceries'"))!;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<UnlinkGoogleList>(), groceries)).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_link"));
        Assert.Single(list.Tasks, t => !t.Deleted);                                                                       // the task stays in Google
        Assert.Equal(1, await w.CountAsync("select count(*) from item where title = 'Stays'"));                                 // the item stays in Todo
        await w.Kit.SqlAsync("update item set title = 'Edited' where title = 'Stays'");
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));                                              // and no longer travels
    }

    [Fact]
    public async Task Linking_a_list_sends_what_is_in_the_area_already()
    {
        var w = await GoogleWorld.StartAsync();
        await using var _ = w;
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Groceries")).Ok);
        var mine = Guid.CreateVersion7();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Shopping')", mine, w.Anna.Id);
        await w.ItemAsync(w.Anna.Id, mine, "Already here");
        await w.LinkAsync(w.Anna, "Groceries", mine);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("Already here", Assert.Single(w.ListOf(Acc, "Groceries").Tasks).Title);
    }

    // ---- errors ----

    [Fact]
    public async Task A_rate_limit_backs_off_with_a_fixed_class_and_a_good_run_resets_it()
    {
        var (w, _, list) = await LinkedAsync();
        await using var _ = w;
        w.Stand.Add(list, "x");
        w.Stand.FailNext = "429";
        await w.RunSyncAsync(w.Anna.Id);
        var conn = (await w.SyncRowAsync(w.Anna.Id))!;
        Assert.Equal(1, conn.FailStreak);
        Assert.Equal("RateLimited", conn.LastError);
        Assert.True(conn.NextSyncAt > DateTimeOffset.UtcNow.AddSeconds(50));
        Assert.Equal("connected", (await w.Svc<OutsideStore>().ViewAsync(w.Anna.Id, GoogleProvider.Name)).State);
        await w.RunSyncAsync(w.Anna.Id);
        conn = (await w.SyncRowAsync(w.Anna.Id))!;
        Assert.Equal(0, conn.FailStreak);
        Assert.Null(conn.LastError);
        Assert.Equal(1, await w.CountAsync("select count(*) from item where title = 'x'"));
    }

    [Fact]
    public async Task A_refused_token_stops_everything_for_that_person_until_they_connect_again()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        foreach (var t in w.OAuth.Access.Keys.ToList()) w.OAuth.Revoked.Add(t);                                                 // the grant was taken back at Google
        foreach (var t in w.OAuth.Refresh.Keys.ToList()) w.OAuth.Revoked.Add(t);
        await w.ItemAsync(w.Anna.Id, area, "Waits");
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("needs_reconnect", (await w.Svc<OutsideStore>().ViewAsync(w.Anna.Id, GoogleProvider.Name)).State);
        Assert.Empty(list.Tasks);
        Assert.Empty(await w.Store.DuePeopleAsync(10));                                                                         // not due while it needs a reconnect
        Assert.Equal(1, await w.CountAsync("select count(*) from google_outbox"));                                              // what waits stays queued
    }
}
