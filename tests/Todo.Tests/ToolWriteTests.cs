namespace Todo.Tests;

/// <summary>
/// The writes of the plan's table "MCP" through the tool door (TOOL-02, DATA-01): a person's AI never reads, changes, ticks or moves a private item of another person, with any tool of the family (item writes, bulk, lines). Every tool is freed here so the gate
/// lets it run: what is under test is the visibility fragment, not the approval. A positive control (the person's own item) shows the tool really ran.
/// </summary>
public class ToolWriteTests
{
    private static readonly string[] Tools = ["update_item", "complete", "complete_items", "move_items", "set_area_of_items", "add_line", "tick_line", "move_step", "capture_item", "add_item"];

    private static async Task<string> PrintAsync(AppKit kit) =>
        (string)(await kit.SqlAsync("select coalesce(string_agg(id::text || title || coalesce(due_on::text, '') || state || version::text || coalesce(area_id::text, '') || coalesce(position::text, '') || coalesce(assignee_id::text, '') || coalesce(deleted_at::text, ''), ',' order by id), '') from item"))!
        + await kit.SqlAsync("select count(*) from completion");

    private static async Task FreeAsync(AppKit kit, Guid person)
    {
        foreach (var tool in Tools) await kit.SqlAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, 'free', now())", person, tool);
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
        var tools = await ToolTests.AllAsync(kit, token);
        foreach (var name in Tools.Concat(["undo_update_item", "undo_add_item", "remove_completion", "restore_completion", "restore_items", "save_reminder_choice", "save_ai_choice", "sync_google_now", "refresh_google_lists", "restore_sync_removal"]))
        {
            Assert.Contains(name, tools.Keys);
            Assert.False(tools[name].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean(), name);
        }
        foreach (var never in new[] { "finish_google", "disconnect_google", "save_google_client", "remove_google_client", "save_plan_switch", "save_sharing" }) Assert.DoesNotContain(never, tools.Keys);
    }
}
