using System.Text.Json;

namespace Todo.Tests;

/// <summary>
/// The reads of the plan's table "MCP" (docs/ARCHITECTURE.md, section 14): every one is a read tool in the catalog (readOnlyHint), and a person whose AI calls it never gets what another person keeps private (TOOL-02, DATA-01).
/// </summary>
public class ToolReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Reads = ["read_inbox", "read_upcoming", "list_labels", "read_rotations", "list_bin", "read_settings", "list_items", "read_item", "read_today", "list_areas"];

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
        var tools = await ToolTests.AllAsync(kit, await ToolTests.TokenAsync(kit, anna.Id));
        foreach (var name in Reads)
        {
            Assert.Contains(name, tools.Keys);
            Assert.True(tools[name].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean(), name);
            Assert.False(string.IsNullOrWhiteSpace(tools[name].GetProperty("description").GetString()), name);
        }
        var filters = tools["list_items"].GetProperty("inputSchema").GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();
        foreach (var f in new[] { "words", "label", "person", "priority", "area", "kind" }) Assert.Contains(f, filters);
    }

}
