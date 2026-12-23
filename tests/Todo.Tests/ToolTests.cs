using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Todo.Tests;

/// <summary>
/// The tools of Todo (docs/DECISIONS.md, end-to-end run of 2026-12-03): what a model sees through the tool door <c>POST /api/mcp/v1</c> and what it may do. The reads run as the one person of the token and show
/// only what that person sees; a write is refused until the person approved it (<c>approval_needed</c>), and then nothing is written. Never the rights of a person (sharing), never the Google connection.
/// </summary>
public class ToolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<string> TokenAsync(AppKit kit, Guid person)
    {
        var data = kit.App.Services.GetRequiredService<DataSources>().Write;
        await using var tx = await SqlTx.BeginAsync(data, Ct);
        var made = (await new AccessTokenStore(data).CreateAsync(tx, person, person, "laptop", 30, false, DateTimeOffset.UtcNow, Ct))!;
        await tx.CommitAsync(Ct);
        return made.Token;
    }

    /// <summary>Every tool the person may use, by name: all pages of the list.</summary>
    internal static async Task<Dictionary<string, JsonElement>> AllAsync(AppKit kit, string token)
    {
        var tools = new Dictionary<string, JsonElement>();
        string? cursor = null;
        do
        {
            var page = (await RpcAsync(kit, token, "tools/list", cursor is null ? new { all = true } : new { all = true, cursor })).GetProperty("result");
            foreach (var t in page.GetProperty("tools").EnumerateArray()) tools.Add(t.GetProperty("name").GetString()!, t);
            cursor = page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
        }
        while (cursor is not null);
        return tools;
    }

    internal static async Task<JsonElement> RpcAsync(AppKit kit, string token, string method, object? parameters = null)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters });
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        var res = await kit.Client.SendAsync(req, Ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
    }

    [Fact]
    public async Task A_model_sees_the_reads_and_writes_of_todo_and_never_the_rights_of_a_person()
    {
        await using var kit = await AppKit.StartAsync();
        var anna = await kit.AddPersonAsync("anna", "member");
        var token = await TokenAsync(kit, anna.Id);
        var tools = await AllAsync(kit, token);
        foreach (var name in new[] { "add_item", "complete", "list_areas", "list_away", "list_items", "list_people", "read_item", "read_today", "read_inbox", "read_upcoming", "list_labels", "read_rotations", "list_bin", "read_week_card", "read_settings" }) Assert.Contains(name, tools.Keys);       // the base adds tools of its own (the person's settings)
        foreach (var never in new[] { "save_item", "save_sharing", "save_assignment", "finish_google", "disconnect_google", "save_google_client", "remove_google_client", "save_plan_switch" }) Assert.DoesNotContain(never, tools.Keys);
        Assert.True(tools["read_today"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(tools["add_item"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        // a model fills in only the title: nothing else is required
        Assert.Equal(["title"], tools["add_item"].GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(["completionId", "itemId"], tools["complete"].GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(e => e.GetString()!).Order().ToArray());
    }

    [Fact]
    public async Task A_read_shows_only_what_the_person_sees_and_a_write_without_an_approval_writes_nothing()
    {
        await using var kit = await AppKit.StartAsync();
        var anna = await kit.AddPersonAsync("anna", "member");
        var ben = await kit.AddPersonAsync("ben", "member");
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, 'Anna private')", Guid.CreateVersion7(), anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, null, 'For everyone')", Guid.CreateVersion7());
        var token = await TokenAsync(kit, ben.Id);

        var items = await RpcAsync(kit, token, "tools/call", new { name = "list_items", arguments = new { } });
        var text = items.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.Contains("For everyone", text);
        Assert.DoesNotContain("Anna private", text);                                    // another person's private item is not in the answer

        var write = await RpcAsync(kit, token, "tools/call", new { name = "add_item", arguments = new { title = "From the model" } });
        Assert.True(write.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Contains("approval_needed", write.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item where title = 'From the model'"));
    }
}
