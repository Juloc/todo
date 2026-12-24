namespace Todo.Tests;

/// <summary>Taking back an act or a whole run of "Aufräumen" (UndoTidy).</summary>
public class TidyUndoTests
{
    [Fact]
    public async Task The_whole_run_goes_back_newest_act_first_and_twice_does_nothing_more()
    {
        await using var t = await TidyKit.StartAsync();
        var a = await t.TaskAsync(t.Anna.Id, 3);
        var b = await t.TaskAsync(t.Anna.Id, 3);
        var chore = await t.ChoreAsync(t.Anna.Id, 30);
        await t.Kit.SqlAsync("update item set not_before = due_on, due_time = '09:30' where id = $1", a);
        var before = await t.PrintAsync();
        var run = Guid.CreateVersion7();
        await t.ApplyAsync(t.Anna, run, 1, (a, "today"), (b, "noday"), (chore, "today"));
        var afterFirst = await t.PrintAsync();
        // a second act on the same item needs it overdue again, which only the clock does: the day is moved back by hand, the version kept
        await t.Kit.SqlAsync("update item set due_on = $2 where id = $1", a, t.Today.AddDays(-1));
        Assert.Equal(1, (await t.ApplyAsync(t.Anna, run, 2, (a, "done"))).Value.Changed);

        var one = await t.UndoAsync(t.Anna, run, 2);
        Assert.Equal((1, 0), (one.Value.Undone, one.Value.Left));
        Assert.Equal("open", await t.ColumnAsync(a, "state"));
        await t.Kit.SqlAsync("update item set due_on = $2 where id = $1", a, t.Today);          // back to what act 1 left
        Assert.Equal(afterFirst, await t.PrintAsync());

        // the earlier act can still be taken back: it got the version the undo made
        var all = await t.UndoAsync(t.Anna, run);
        Assert.Equal((3, 0), (all.Value.Undone, all.Value.Left));
        Assert.Equal(before, await t.PrintAsync());
        var twice = await t.UndoAsync(t.Anna, run);
        Assert.Equal((0, 0), (twice.Value.Undone, twice.Value.Left));
        Assert.Equal(before, await t.PrintAsync());
    }

    [Fact]
    public async Task A_run_is_only_its_own_persons()
    {
        await using var t = await TidyKit.StartAsync();
        var house = await t.TaskAsync(null, 3);
        var run = Guid.CreateVersion7();
        await t.ApplyAsync(t.Anna, run, 1, (house, "today"));
        Assert.Equal("not_found", (await t.UndoAsync(t.Ben, run)).Error!.Code);
        Assert.Equal(2, await t.ColumnAsync(house, "version"));
    }

    [Fact]
    public async Task What_somebody_else_changed_since_is_left_and_counted()
    {
        await using var t = await TidyKit.StartAsync();
        var items = new List<Guid>();
        for (var i = 0; i < 85; i++) items.Add(await t.TaskAsync(null, i + 1));
        var run = Guid.CreateVersion7();
        await t.ApplyAsync(t.Anna, run, 1, [.. items.Select((id, i) => (id, i % 2 == 0 ? "today" : "done"))]);
        var half = items.Where((_, i) => i % 2 == 0 ? i % 4 == 0 : i % 4 == 1).ToArray();
        await t.Kit.SqlAsync("update item set title = 'changed', version = version + 1 where id = any($1)", half);

        var undone = await t.UndoAsync(t.Anna, run);
        Assert.Equal((85 - half.Length, half.Length), (undone.Value.Undone, undone.Value.Left));
        Assert.Equal((long)(85 - half.Length), await t.Kit.SqlAsync("select count(*) from item where state = 'open' and due_on < $1", t.Today));
        Assert.Equal(half.Length, (await t.StateAsync(t.Anna)).Changed);
    }

    [Fact]
    public async Task A_task_with_older_history_opens_again_when_its_done_is_taken_back()
    {
        await using var t = await TidyKit.StartAsync();
        var item = await t.TaskAsync(t.Anna.Id, 3);
        await t.Kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, $4, now(), 'tap')", Guid.CreateVersion7(), item, t.Anna.Id, t.Today.AddDays(-50));
        var run = Guid.CreateVersion7();
        await t.ApplyAsync(t.Anna, run, 1, (item, "done"));
        Assert.Equal(1, (await t.UndoAsync(t.Anna, run)).Value.Undone);
        Assert.Equal("open", await t.ColumnAsync(item, "state"));
        Assert.Equal(1L, await t.Kit.SqlAsync("select count(*) from completion"));
    }
}
