using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Todo.Tests;

/// <summary>
/// The Undo of a routine write tool, end to end: the tool runs in the mode "do it, tell me, let me undo" through the tool door, then the person presses Undo on "what my AI did" (a post of their own session) and the step is undone (TOOL-03, TOOL-06).
/// </summary>
public class ToolUndoTests
{
    internal static async Task FreeAsync(AppKit kit, Guid person, params string[] tools)
    {
        foreach (var tool in tools) await kit.SqlAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, 'do_and_tell', now())", person, tool);
    }

    /// <summary>Calls a tool as the person's AI (freed in do_and_tell) and returns the line of its history, then presses Undo for it as the person.</summary>
    internal static async Task<(string Text, long Line)> CallAsync(AppKit kit, (Guid Id, string Token) person, string tool, object args)
    {
        var token = await ToolTests.TokenAsync(kit, person.Id);
        var (error, text) = await ToolReadTests.CallAsync(kit, token, tool, args);
        Assert.False(error, text);
        var line = (long)(await kit.SqlAsync("select id from account_audit where user_id = $1 and event = 'tool.call' order by id desc limit 1", person.Id))!;
        return (text, line);
    }

    internal static async Task<HttpStatusCode> PressUndoAsync(AppKit kit, (Guid Id, string Token) person, long line) =>
        (await kit.PostAsync("/settings/ai-activity", person.Token, ("line", line.ToString()))).StatusCode;

    internal static async Task UndoAsync(AppKit kit, (Guid Id, string Token) person, long line) =>
        Assert.True(await PressUndoAsync(kit, person, line) is HttpStatusCode.SeeOther or HttpStatusCode.OK);

    [Fact]
    public async Task Undo_of_add_item_puts_the_item_in_the_bin_and_the_undo_alone_does_nothing()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        await FreeAsync(kit, anna.Id, "add_item");
        var (text, line) = await CallAsync(kit, anna, "add_item", new { title = "Made by the AI" });
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where title = 'Made by the AI' and deleted_at is null"));
        await UndoAsync(kit, anna, line);
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item where title = 'Made by the AI' and deleted_at is null"));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where title = 'Made by the AI' and deleted_at is not null"));      // in the bin, not gone

        // the undo tool called by itself, for an item no AI call made, changes nothing
        var own = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, 'Mine')", own, anna.Id);
        await FreeAsync(kit, anna.Id, "undo_add_item");
        var (error, _) = await ToolReadTests.CallAsync(kit, await ToolTests.TokenAsync(kit, anna.Id), "undo_add_item", new { id = own });
        Assert.True(error);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is null", own));
    }

    [Fact]
    public async Task Undo_of_complete_takes_the_completion_back_and_a_completion_id_that_exists_is_refused()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var item = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Water the plants', current_date)", item, anna.Id);
        await FreeAsync(kit, anna.Id, "complete");
        var (_, line) = await CallAsync(kit, anna, "complete", new { itemId = item, completionId = Guid.CreateVersion7() });
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from completion where item_id = $1", item));
        await UndoAsync(kit, anna, line);
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from completion where item_id = $1", item));
        Assert.Equal("open", await kit.SqlAsync("select state from item where id = $1", item));

        // the person's own earlier tick is never "made" by an AI call: the same id is refused, so no Undo could delete it
        var mine = Guid.CreateVersion7();
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, entered_at, source) values ($1, $2, $3, current_date, now(), now(), 'tap')", mine, item, anna.Id);
        var (error, text) = await ToolReadTests.CallAsync(kit, await ToolTests.TokenAsync(kit, anna.Id), "complete", new { itemId = item, completionId = mine });
        Assert.True(error);
        Assert.Contains("completion.exists", text);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from completion where id = $1", mine));
    }

    [Fact]
    public async Task Undo_of_update_item_puts_the_old_values_back_and_refuses_when_the_item_changed_after()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var item = Guid.CreateVersion7();
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Garden', 'home')", area, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, note, due_on, minutes, priority, area_id) values ($1, $2, 'Water the plants', 'every other day', current_date, 15, 2, $3)", item, anna.Id, area);
        await FreeAsync(kit, anna.Id, "update_item");
        var (_, line) = await CallAsync(kit, anna, "update_item", new { id = item, version = 1, title = "Water the garden", priority = 1, minutes = 30, dueOn = DateOnly.FromDateTime(DateTime.Today.AddDays(5)).ToString("yyyy-MM-dd") });
        Assert.Equal("Water the garden", await kit.SqlAsync("select title from item where id = $1", item));
        Assert.Equal((short)1, await kit.SqlAsync("select priority from item where id = $1", item));
        await UndoAsync(kit, anna, line);
        Assert.Equal("Water the plants", await kit.SqlAsync("select title from item where id = $1", item));
        Assert.Equal("every other day", await kit.SqlAsync("select note from item where id = $1", item));
        Assert.Equal((short)2, await kit.SqlAsync("select priority from item where id = $1", item));
        Assert.Equal((short)15, await kit.SqlAsync("select minutes from item where id = $1", item));
        Assert.Equal(true, await kit.SqlAsync("select due_on = current_date from item where id = $1", item));
        Assert.Equal(area, await kit.SqlAsync("select area_id from item where id = $1", item));

        // a change made after the AI's (by the person, with a newer version) is not overwritten by the undo
        var version = (int)(await kit.SqlAsync("select version from item where id = $1", item))!;
        var (_, second) = await CallAsync(kit, anna, "update_item", new { id = item, version, title = "AI title" });
        await kit.SqlAsync("update item set title = 'Person title', version = version + 1 where id = $1", item);
        Assert.Equal(HttpStatusCode.Conflict, await PressUndoAsync(kit, anna, second));
        Assert.Equal("Person title", await kit.SqlAsync("select title from item where id = $1", item));
    }

    [Fact]
    public async Task An_undo_is_used_up_by_its_press_and_refuses_an_item_changed_since_the_call()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        await FreeAsync(kit, anna.Id, "add_item", "undo_add_item");
        var token = await ToolTests.TokenAsync(kit, anna.Id);

        // the AI adds, the person presses Undo (bin), takes the item back from the bin: the AI cannot bin it again with undo_add_item
        var (text, line) = await CallAsync(kit, anna, "add_item", new { title = "Added once" });
        var id = (Guid)(await kit.SqlAsync("select id from item where title = 'Added once'"))!;
        await UndoAsync(kit, anna, line);
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is null", id));
        await kit.SqlAsync("update item set deleted_at = null where id = $1", id);
        var (error, _) = await ToolReadTests.CallAsync(kit, token, "undo_add_item", new { id });
        Assert.True(error);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is null", id));

        // an item the person changed after the AI made it is not binned by the Undo
        var (_, second) = await CallAsync(kit, anna, "add_item", new { title = "Changed later" });
        await kit.SqlAsync("update item set title = 'Person edited', version = version + 1 where title = 'Changed later'");
        Assert.Equal(HttpStatusCode.Conflict, await PressUndoAsync(kit, anna, second));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where title = 'Person edited' and deleted_at is null"));
    }
}
