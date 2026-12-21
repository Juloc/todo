using System.Text.Json;

namespace Todo.Tests;

/// <summary>
/// The reads of the plan's table "MCP" (docs/ARCHITECTURE.md, section 14): every one is a read tool in the catalog (readOnlyHint), and a person whose AI calls it never gets what another person keeps private (TOOL-02, DATA-01).
/// </summary>
public class ToolReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Reads = ["read_inbox", "read_upcoming", "list_labels", "read_rotations", "list_bin", "read_week_card", "read_settings", "list_items", "read_item", "read_today", "list_areas"];

    internal static async Task<(bool Error, string Text)> CallAsync(AppKit kit, string token, string tool, object arguments)
    {
        var res = await ToolTests.RpcAsync(kit, token, "tools/call", new { name = tool, arguments });
        var result = res.GetProperty("result");
        return (result.TryGetProperty("isError", out var e) && e.GetBoolean(), result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }

    [Fact]
    public async Task Every_new_read_is_in_the_catalog_as_read_only_and_has_its_own_line()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var list = await ToolTests.RpcAsync(kit, await ToolTests.TokenAsync(kit, anna.Id), "tools/list", new { all = true });
        var tools = list.GetProperty("result").GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        foreach (var name in Reads)
        {
            Assert.Contains(name, tools.Keys);
            Assert.True(tools[name].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean(), name);
            Assert.False(string.IsNullOrWhiteSpace(tools[name].GetProperty("description").GetString()), name);
        }
        var filters = tools["list_items"].GetProperty("inputSchema").GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();
        foreach (var f in new[] { "words", "label", "person", "priority", "area", "kind" }) Assert.Contains(f, filters);
    }

    [Fact]
    public async Task Person_B_never_reads_a_private_item_of_person_A_through_any_read_tool()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var ben = await kit.AddPersonAsync("ben", "member");
        var inbox = Guid.CreateVersion7();
        var due = Guid.CreateVersion7();
        var chore = Guid.CreateVersion7();
        var binned = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, note) values ($1, $2, 'Anna inbox secret', 'needle in the note')", inbox, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on, priority) values ($1, $2, 'Anna due secret', current_date + 1, 1)", due, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, 'Anna chore secret', 'every', 1, 'day', current_date)", chore, anna.Id);
        await kit.SqlAsync("insert into item_rotation (item_id, user_id, sort) values ($1, $2, 1), ($1, $3, 2)", chore, anna.Id, ben.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, deleted_at) values ($1, $2, 'Anna bin secret', now())", binned, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title, deleted_at) values ($1, null, 'Household bin thing', now())", Guid.CreateVersion7());
        await kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, $2, 'Anna label secret', 1)", Guid.CreateVersion7(), anna.Id);
        var token = await ToolTests.TokenAsync(kit, ben.Id);

        foreach (var (tool, args) in new (string, object)[] {
            ("read_inbox", new { }), ("read_upcoming", new { }), ("list_labels", new { }), ("read_rotations", new { }), ("list_bin", new { }), ("read_week_card", new { }), ("read_settings", new { }),
            ("list_items", new { }), ("list_items", new { words = "needle" }), ("list_items", new { priority = 1 }), ("read_today", new { }), ("read_item", new { id = inbox }), ("read_item", new { id = chore }) })
        {
            var (_, text) = await CallAsync(kit, token, tool, args);
            Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(inbox.ToString(), text);
        }
        var (_, bin) = await CallAsync(kit, token, "list_bin", new { });
        Assert.Contains("Household bin thing", bin);                     // what Ben may bring back is there
        var (_, own) = await CallAsync(kit, await ToolTests.TokenAsync(kit, anna.Id), "list_items", new { words = "needle" });
        Assert.Contains("Anna inbox secret", own);                       // and the owner finds her own item by a word of the note
    }
}
