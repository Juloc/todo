using System.Diagnostics;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Tests;

/// <summary>One act of "Aufräumen" (ApplyTidy), against a real PostgreSQL.</summary>
public class TidyApplyTests
{
    [Fact]
    public async Task Each_choice_does_its_own_thing()
    {
        await using var t = await TidyKit.StartAsync();
        var toToday = await t.TaskAsync(t.Anna.Id, 3);
        var toMonday = await t.TaskAsync(t.Anna.Id, 3);
        var noDay = await t.TaskAsync(t.Anna.Id, 3);
        var done = await t.TaskAsync(t.Anna.Id, 3);
        await t.Kit.SqlAsync("update item set not_before = due_on, due_time = '09:30' where id = any($1)", new[] { toToday, noDay });

        var made = await t.ApplyAsync(t.Anna, Guid.CreateVersion7(), 1, (toToday, "today"), (toMonday, "monday"), (noDay, "noday"), (done, "done"));
        Assert.True(made.Ok, made.Error?.Code);
        Assert.Equal((1, 4, 0, 0), (made.Value.Act, made.Value.Changed, made.Value.LeftAlone, made.Value.Google));
        Assert.True(await t.DayIsAsync(toToday, "due_on", t.Today));
        Assert.True(await t.DayIsAsync(toMonday, "due_on", t.Monday));
        Assert.Equal(true, await t.ColumnAsync(noDay, "due_on is null and due_time is null"));
        Assert.Equal("done", await t.ColumnAsync(done, "state"));
        Assert.Equal(1L, await t.Kit.SqlAsync("select count(*) from completion where item_id = $1 and done_by = $2", done, t.Anna.Id));
        Assert.Equal(4L, await t.Kit.SqlAsync("select count(*) from item where deleted_at is null"));          // never a delete
        Assert.Empty((await t.ListAsync(t.Anna)).Items);
    }

    /// <summary>A repeating item that is overdue is really due on the chosen day afterwards, with and without a history.</summary>
    [Theory]
    [InlineData("every", "week", false, "today")]
    [InlineData("every", "week", true, "today")]
    [InlineData("every", "month", true, "monday")]
    [InlineData("after", "day", false, "monday")]
    [InlineData("after", "week", true, "today")]
    [InlineData("weekdays", "week", false, "today")]
    [InlineData("weekdays", "week", true, "monday")]
    public async Task A_repeating_item_is_due_on_the_new_day(string kind, string unit, bool history, string what)
    {
        await using var t = await TidyKit.StartAsync();
        var target = what == "today" ? t.Today : t.Monday;
        var chore = await t.ChoreAsync(t.Anna.Id, 200, kind, n: 2, unit, days: kind == "weekdays" ? 1 << Recurrence.DayBit(target) : 0);
        if (history)
            await t.Kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, due_on, source) values ($1, $2, $3, $4, now(), $4, 'tap')", Guid.CreateVersion7(), chore, t.Anna.Id, t.Today.AddDays(-100));
        Assert.True((await t.ListAsync(t.Anna)).Items.Single(i => i.Id == chore).Repeats);

        Assert.Equal(1, (await t.ApplyAsync(t.Anna, Guid.CreateVersion7(), 1, (chore, what))).Value.Changed);
        var read = await t.Kit.RunAsync(t.Anna.Token, t.Svc<ReadItem>(), chore);
        Assert.Equal(target, TodayPlan.Due(read.Value.Item));
    }

    /// <summary>A chore on weekdays cannot be due on a day it does not come: it gets the first of its days from the chosen one, also when it comes only every other week.</summary>
    [Fact]
    public async Task A_weekday_chore_gets_the_first_of_its_days_from_the_chosen_one()
    {
        await using var t = await TidyKit.StartAsync();
        var other = t.Today.AddDays(2);
        var days = 1 << Recurrence.DayBit(other);
        var chore = await t.ChoreAsync(t.Anna.Id, 200, "weekdays", n: 2, days: days);
        Assert.Equal(1, (await t.ApplyAsync(t.Anna, Guid.CreateVersion7(), 1, (chore, "today"))).Value.Changed);
        Assert.True(await t.DayIsAsync(chore, "starts_on", other));
        Assert.Equal(other, Recurrence.Next(new Rule("weekdays", 2, "week", days), other, null, null));
    }

    [Fact]
    public async Task What_cannot_take_its_choice_is_left_alone_and_counted_and_the_rest_goes_on()
    {
        await using var t = await TidyKit.StartAsync();
        var good = await t.TaskAsync(t.Anna.Id, 2);
        var chore = await t.ChoreAsync(t.Anna.Id, 30);
        var future = await t.TaskAsync(t.Anna.Id, -3);
        var done = await t.TaskAsync(t.Anna.Id, 2);
        await t.Kit.SqlAsync("update item set state = 'done' where id = $1", done);
        var secret = await t.TaskAsync(t.Ben.Id, 2, "Ben private");
        var shared = await t.TaskAsync(t.Ben.Id, 2, "Ben shared");
        await t.Kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", shared, t.Anna.Id);
        var run = Guid.CreateVersion7();
        (Guid, string)[] post = [(good, "today"), (chore, "noday"), (future, "done"), (done, "today"), (secret, "done"), (shared, "today"), (Guid.CreateVersion7(), "today")];

        var made = await t.ApplyAsync(t.Anna, run, 1, post);
        Assert.True(made.Ok, made.Error?.Code);
        Assert.Equal((2, 5), (made.Value.Changed, made.Value.LeftAlone));
        Assert.Equal("open", await t.ColumnAsync(secret, "state"));
        Assert.Equal(1, await t.ColumnAsync(secret, "version"));
        Assert.Equal(1, await t.ColumnAsync(chore, "version"));
        Assert.Equal(2, await t.ColumnAsync(shared, "version"));

        // the same post again changes nothing and answers the same
        await t.Kit.SqlAsync("update item set due_on = $2 where id = $1", good, t.Today.AddDays(-9));
        var again = await t.ApplyAsync(t.Anna, run, 1, post);
        Assert.Equal((2, 5), (again.Value.Changed, again.Value.LeftAlone));
        Assert.True(await t.DayIsAsync(good, "due_on", t.Today.AddDays(-9)));
        // another person cannot write into this run
        Assert.Equal("not_found", (await t.ApplyAsync(t.Ben, run, 2, (secret, "today"))).Error!.Code);
        Assert.False((await t.ApplyAsync(t.Anna, run, 2, (good, "tomorrow"))).Ok);
    }

    [Fact]
    public async Task Without_the_right_to_write_nothing_happens()
    {
        await using var t = await TidyKit.StartAsync(o => o with { Roles = [.. o.Roles, new("viewer", new Base.Core.Localized("Viewer", "Ansicht"), ["items.read"])] });
        var viewer = await t.Kit.AddPersonAsync("vera", "viewer");
        var item = await t.TaskAsync(null, 2);
        Assert.False((await t.ApplyAsync(viewer, Guid.CreateVersion7(), 1, (item, "done"))).Ok);
        Assert.False((await t.UndoAsync(viewer, Guid.CreateVersion7())).Ok);
        Assert.Equal(1, await t.ColumnAsync(item, "version"));
        Assert.Single((await t.ListAsync(viewer)).Items);
    }

    [Fact]
    public async Task Eighty_five_items_take_less_than_a_second_and_runs_from_before_yesterday_go()
    {
        await using var t = await TidyKit.StartAsync();
        Guid old = Guid.CreateVersion7(), yesterday = Guid.CreateVersion7();
        await t.Kit.SqlAsync("insert into tidy_run (id, user_id, started_at, last_at) values ($1, $2, now() - interval '48 hours', now() - interval '48 hours')", old, t.Anna.Id);
        await t.Kit.SqlAsync("insert into tidy_run (id, user_id, started_at, last_at) values ($1, $2, now() - interval '24 hours', now() - interval '24 hours')", yesterday, t.Anna.Id);
        var items = new List<(Guid, string)>();
        string[] whats = ["today", "monday", "noday", "done"];
        for (var i = 0; i < 85; i++) items.Add((i % 10 == 0 ? await t.ChoreAsync(t.Anna.Id, 40) : await t.TaskAsync(t.Anna.Id, i + 1), i % 10 == 0 ? "done" : whats[i % 4]));
        await t.ApplyAsync(t.Anna, Guid.CreateVersion7(), 1, (await t.TaskAsync(t.Anna.Id, 1), "done"));          // the first call of a fresh process compiles; what is measured is the act
        var watch = Stopwatch.StartNew();
        var made = await t.ApplyAsync(t.Anna, Guid.CreateVersion7(), 1, [.. items]);
        watch.Stop();
        Assert.Equal((85, 0), (made.Value.Changed, made.Value.LeftAlone));
        Assert.True(watch.ElapsedMilliseconds < 1000, watch.ElapsedMilliseconds + " ms");
        Assert.Equal(0L, await t.Kit.SqlAsync("select count(*) from tidy_run where id = $1", old));
        Assert.Equal(1L, await t.Kit.SqlAsync("select count(*) from tidy_run where id = $1", yesterday));
    }

    [Fact]
    public async Task The_tools_read_for_a_model_and_work_through_the_tool_door()
    {
        await using var t = await TidyKit.StartAsync();
        var item = await t.TaskAsync(t.Anna.Id, 2);
        foreach (var tool in new[] { "apply_tidy", "undo_tidy" })
            await t.Kit.SqlAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, 'free', now())", t.Anna.Id, tool);
        var token = await ToolTests.TokenAsync(t.Kit, t.Anna.Id);
        var tools = await ToolTests.AllAsync(t.Kit, token);
        foreach (var tool in new[] { "apply_tidy", "undo_tidy" })
        {
            Assert.False(tools[tool].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
            Assert.False(tools[tool].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        }
        Assert.DoesNotContain("read_tidy", tools.Keys);
        var run = Guid.CreateVersion7();
        var (error, text) = await ToolReadTests.CallAsync(t.Kit, token, "apply_tidy", new { run, act = 1, items = new[] { new { item, what = "today" } } });
        Assert.False(error, text);
        Assert.Equal(2, await t.ColumnAsync(item, "version"));
        (error, text) = await ToolReadTests.CallAsync(t.Kit, token, "undo_tidy", new { run });
        Assert.False(error, text);
        Assert.Equal(3, await t.ColumnAsync(item, "version"));
    }
}
