namespace Todo.Tests;

/// <summary>
/// The writes of the plan's table "MCP" through the tool door (TOOL-02, DATA-01): a person's AI never reads, changes, ticks or moves a private item of another person, with any tool of the family (item writes, bulk, lines). Every tool is freed here so the gate
/// lets it run: what is under test is the visibility fragment, not the approval. A positive control (the person's own item) shows the tool really ran.
/// </summary>
public class ToolWriteTests
{
    private static readonly string[] Tools = ["update_item", "complete", "complete_items", "move_items", "set_area_of_items", "add_line", "tick_line", "move_step", "capture_item", "add_item", "act_on_week_card"];

    private static async Task<string> PrintAsync(AppKit kit) =>
        (string)(await kit.SqlAsync("select coalesce(string_agg(id::text || title || coalesce(due_on::text, '') || state || version::text || coalesce(area_id::text, '') || coalesce(position::text, '') || coalesce(assignee_id::text, '') || coalesce(deleted_at::text, ''), ',' order by id), '') from item"))!
        + await kit.SqlAsync("select count(*) from completion");

    private static async Task FreeAsync(AppKit kit, Guid person)
    {
        foreach (var tool in Tools) await kit.SqlAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, 'free', now())", person, tool);
    }

    [Fact]
    public async Task Person_B_never_changes_ticks_or_moves_a_private_item_of_person_A_with_any_write_tool()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var ben = await kit.AddPersonAsync("ben", "member");
        Guid solo = Guid.CreateVersion7(), list = Guid.CreateVersion7(), line = Guid.CreateVersion7(), project = Guid.CreateVersion7(), step1 = Guid.CreateVersion7(), step2 = Guid.CreateVersion7(), area = Guid.CreateVersion7(), own = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Anna solo', current_date)", solo, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, holds) values ($1, $2, 'Anna list', 'checklist')", list, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'Anna line', 1)", line, anna.Id, list);
        await kit.SqlAsync("insert into item (id, owner_id, title, holds) values ($1, $2, 'Anna project', 'project')", project, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'Step one', 1), ($4, $2, $3, 'Step two', 2)", step1, anna.Id, project, step2);
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Bens area', 'home')", area, ben.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Ben own', current_date)", own, ben.Id);
        await FreeAsync(kit, ben.Id);
        var token = await ToolTests.TokenAsync(kit, ben.Id);
        var before = await PrintAsync(kit);

        // item writes
        await ToolReadTests.CallAsync(kit, token, "update_item", new { id = solo, version = 1, title = "Taken over", priority = 1, areaId = area });
        await ToolReadTests.CallAsync(kit, token, "complete", new { itemId = solo, completionId = Guid.CreateVersion7() });
        await ToolReadTests.CallAsync(kit, token, "act_on_week_card", new { entry = Guid.CreateVersion7(), act = "drop" });
        // bulk
        await ToolReadTests.CallAsync(kit, token, "complete_items", new { ids = new[] { solo, list, project } });
        await ToolReadTests.CallAsync(kit, token, "move_items", new { ids = new[] { solo, project }, day = DateOnly.FromDateTime(DateTime.Today.AddDays(3)).ToString("yyyy-MM-dd") });
        await ToolReadTests.CallAsync(kit, token, "set_area_of_items", new { ids = new[] { solo, list }, target = area });
        // lines
        await ToolReadTests.CallAsync(kit, token, "add_line", new { parent = list, title = "Sneaked in" });
        await ToolReadTests.CallAsync(kit, token, "add_line", new { parent = project, title = "Sneaked step" });
        await ToolReadTests.CallAsync(kit, token, "tick_line", new { line, done = true });
        await ToolReadTests.CallAsync(kit, token, "move_step", new { line = step2, dir = -1 });
        Assert.Equal(before, await PrintAsync(kit));

        // control: the same tools do their work on Ben's own item
        var (error, text) = await ToolReadTests.CallAsync(kit, token, "move_items", new { ids = new[] { own }, day = DateOnly.FromDateTime(DateTime.Today.AddDays(3)).ToString("yyyy-MM-dd") });
        Assert.False(error, text);
        Assert.NotEqual(before, await PrintAsync(kit));
        Assert.Equal(true, await kit.SqlAsync("select due_on = current_date + 3 from item where id = $1", own));
    }

    [Fact]
    public async Task The_catalog_lists_the_nine_main_tools_and_marks_writes_as_not_read_only()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var token = await ToolTests.TokenAsync(kit, anna.Id);
        var main = await ToolTests.RpcAsync(kit, token, "tools/list", null);
        var names = main.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToHashSet();
        foreach (var name in new[] { "read_today", "list_items", "read_item", "list_areas", "add_item", "capture_item", "update_item", "complete", "move_items" }) Assert.Contains(name, names);
        Assert.DoesNotContain("complete_items", names);                     // found by search, not listed
        var all = await ToolTests.RpcAsync(kit, token, "tools/list", new { all = true });
        var tools = all.GetProperty("result").GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        foreach (var name in Tools.Concat(["undo_update_item", "undo_add_item", "remove_completion", "restore_completion", "restore_items", "save_reminder_choice", "save_ai_choice", "sync_google_now", "refresh_google_lists", "restore_sync_removal"]))
        {
            Assert.Contains(name, tools.Keys);
            Assert.False(tools[name].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean(), name);
        }
        foreach (var never in new[] { "finish_google", "disconnect_google", "save_google_client", "remove_google_client", "save_plan_switch", "save_sharing" }) Assert.DoesNotContain(never, tools.Keys);
    }
}
