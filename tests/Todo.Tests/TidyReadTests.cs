using Todo.Logic;

namespace Todo.Tests;

/// <summary>What "Aufräumen" lists: the blocks (pure), and whose overdue items come back.</summary>
public class TidyReadTests
{
    [Theory]
    [InlineData(1, false, "week")]
    [InlineData(7, false, "week")]
    [InlineData(8, false, "month")]
    [InlineData(31, false, "month")]
    [InlineData(32, false, "quarter")]
    [InlineData(92, false, "quarter")]
    [InlineData(93, false, "older")]
    [InlineData(1, true, "repeat")]
    [InlineData(400, true, "repeat")]
    public void The_block_is_by_age_and_every_repeating_item_is_in_repeat(int late, bool repeats, string block) => Assert.Equal(block, TidyBlocks.Of(late, repeats));

    [Theory]
    [InlineData("2026-12-21", "2026-12-28")]     // a Monday: the one in a week
    [InlineData("2026-12-24", "2026-12-28")]
    [InlineData("2026-12-27", "2026-12-28")]     // a Sunday
    public void Monday_is_the_next_one_after_today(string today, string monday) => Assert.Equal(DateOnly.Parse(monday), TidyBlocks.NextMonday(DateOnly.Parse(today)));

    [Fact]
    public async Task Only_the_overdue_open_top_level_items_the_person_sees_come_oldest_first()
    {
        await using var t = await TidyKit.StartAsync();
        var mine = await t.TaskAsync(t.Anna.Id, 3, "Mine");
        var house = await t.TaskAsync(null, 40, "House");
        var chore = await t.ChoreAsync(t.Anna.Id, 10, title: "Water");
        var shared = await t.TaskAsync(t.Ben.Id, 100, "Shared");
        var secret = await t.TaskAsync(t.Ben.Id, 5, "Secret");
        await t.Kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", shared, t.Anna.Id);
        await t.TaskAsync(t.Anna.Id, 0, "Today");
        await t.TaskAsync(t.Anna.Id, -2, "Later");
        var done = await t.TaskAsync(t.Anna.Id, 4, "Done");
        await t.Kit.SqlAsync("update item set state = 'done' where id = $1", done);
        var paused = await t.TaskAsync(t.Anna.Id, 4, "Paused");
        await t.Kit.SqlAsync("update item set paused = true where id = $1", paused);
        var project = await t.TaskAsync(t.Anna.Id, 4, "Project");
        await t.Kit.SqlAsync("update item set holds = 'project' where id = $1", project);
        await t.Kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position, due_on) values ($1, $2, $3, 'Step', 1, $4)", Guid.CreateVersion7(), t.Anna.Id, project, t.Today.AddDays(-4));
        await t.Kit.SqlAsync("update item set note = 'the note' where id = any($1)", new[] { mine, house });
        var label = Guid.CreateVersion7();
        await t.Kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, $2, 'red', 1)", label, t.Anna.Id);
        await t.Kit.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2)", mine, label);

        var list = await t.ListAsync(t.Anna, mine);
        Assert.Equal([shared, house, chore, mine], list.Items.Select(i => i.Id).ToArray());
        Assert.False(list.Capped);
        Assert.Equal(["older", "quarter", "repeat", "week"], list.Items.Select(i => i.Block).ToArray());
        Assert.DoesNotContain(list.Items, i => i.Id == secret);
        var one = list.Items.Single(i => i.Id == mine);
        Assert.Equal((t.Today.AddDays(-3), 3, "the note", false, false, t.Anna.Id, "anna"), (one.Day, one.LateDays, one.Note, one.Repeats, one.Google, one.PersonId!.Value, one.PersonName));
        Assert.Equal("red", Assert.Single(one.Labels).Name);
        Assert.Null(list.Items.Single(i => i.Id == house).Note);          // a note only for the one asked
        Assert.Null(list.Items.Single(i => i.Id == house).PersonId);
    }

    [Fact]
    public async Task At_most_500_and_it_says_when_there_are_more()
    {
        await using var t = await TidyKit.StartAsync();
        await t.Kit.SqlAsync("insert into item (id, owner_id, title, due_on) select gen_random_uuid(), $1, 'n' || g, $2::date - g from generate_series(1, 501) g", t.Anna.Id, t.Today);
        var list = await t.ListAsync(t.Anna);
        Assert.Equal(500, list.Items.Length);
        Assert.True(list.Capped);
        Assert.Equal(501, list.Items[0].LateDays);
    }
}
