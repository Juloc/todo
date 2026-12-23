using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Services;

namespace Todo.Tests;

/// <summary>
/// The tools that delete or take away (the owner said yes, 2026-12-22; each is dangerous, so it is never freed and always asks): the catalog says destructiveHint, the door refuses them without an approval, and the services behind them (run as a person, the way the page
/// or the door does) never touch a private item, area or label of another person (TOOL-02, DATA-01).
/// </summary>
public class ToolDangerTests
{
    private static readonly string[] Dangerous = ["delete_item", "delete_items", "delete_line", "delete_area", "delete_label", "delete_away", "remove_completion", "link_google_list", "take_out_of_google"];

    private static async Task<Result<TOut>> RunAsync<TIn, TOut>(AppKit kit, string token, Service<TIn, TOut> service, TIn input)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        return await rs.Run(service, input, default);
    }

    private static T Svc<T>(AppKit kit) where T : class => kit.App.Services.GetRequiredService<T>();

    [Fact]
    public async Task The_catalog_marks_every_deleting_tool_destructive_and_lists_ten_main_tools()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var token = await ToolTests.TokenAsync(kit, anna.Id);
        var main = await ToolTests.RpcAsync(kit, token, "tools/list", null);
        var names = main.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToHashSet();
        foreach (var name in new[] { "read_today", "list_items", "read_item", "list_areas", "add_item", "capture_item", "update_item", "complete", "move_items", "delete_item" }) Assert.Contains(name, names);
        var tools = await ToolTests.AllAsync(kit, token);
        foreach (var name in Dangerous) Assert.True(tools[name].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean(), name);
        Assert.False(tools["add_item"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        foreach (var name in new[] { "save_area", "save_label", "set_item_labels", "save_away", "assign_items", "link_google_list", "unlink_google_list", "unshare_item", "delete_items" }) Assert.Contains(name, tools.Keys);
        Assert.DoesNotContain("save_sharing", tools.Keys);                 // giving rights stays with the person
        Assert.DoesNotContain("save_assignment", tools.Keys);
    }

    [Fact]
    public async Task Every_tool_says_whether_it_goes_out_and_whether_it_answers_foreign_text()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var tools = typeof(AddItem).Assembly.GetTypes().Where(t => ToolMarks.IsTool(t)).Select(t => (IService)kit.App.Services.GetRequiredService(t)).ToList();
        Assert.Empty(ToolMarks.UnsaidOut(tools));
        Assert.Empty(tools.Where(t => !t.Info.IsRead && t.Info.GoesOut is null).Select(t => t.GetType().Name));
        Assert.Equal(["link_google_list", "save_ai_choice", "take_out_of_google", "write_google_item"], tools.Where(t => t.Info.GoesOut == true).Select(t => ToolMarks.Name(t.GetType())).Order());
        // titles and notes: another person or Google may have written them
        Assert.Equal(["list_bin", "list_items", "read_inbox", "read_item", "read_rotations", "read_settings", "read_today", "read_upcoming", "read_week_card"],
            tools.Where(t => t.Info.ForeignText).Select(t => ToolMarks.Name(t.GetType())).Order());
    }

    [Fact]
    public async Task A_deleting_tool_never_runs_without_an_approval_even_when_the_person_freed_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var item = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, 'Keep me')", item, anna.Id);
        await kit.SqlAsync("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, 'delete_item', 'free', now())", anna.Id);
        var (error, text) = await ToolReadTests.CallAsync(kit, await ToolTests.TokenAsync(kit, anna.Id), "delete_item", new { id = item, version = 1 });
        Assert.True(error);
        Assert.Contains("approval_needed", text);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is null", item));
    }

    [Fact]
    public async Task Person_B_never_deletes_or_changes_a_private_item_area_or_label_of_person_A_with_any_of_these_tools()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var ben = await kit.AddPersonAsync("ben", "member");
        Guid solo = Guid.CreateVersion7(), other = Guid.CreateVersion7(), list = Guid.CreateVersion7(), line = Guid.CreateVersion7(), area = Guid.CreateVersion7(), label = Guid.CreateVersion7(), shared = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, 'Anna solo'), ($3, $2, 'Anna other')", solo, anna.Id, other);
        await kit.SqlAsync("insert into item (id, owner_id, title, holds) values ($1, $2, 'Anna list', 'checklist')", list, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'Anna line', 1)", line, anna.Id, list);
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Anna area', 'home')", area, anna.Id);
        await kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, $2, 'Anna label', 1)", label, anna.Id);
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, 'Anna shared with Ben')", shared, anna.Id);
        await kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", shared, ben.Id);
        async Task<string> PrintAsync() =>
            (string)(await kit.SqlAsync("select coalesce(string_agg(id::text || title || state || version::text || coalesce(deleted_at::text, '') || coalesce(area_id::text, '') || coalesce(assignee_id::text, ''), ',' order by id), '') from item"))!
            + (string)(await kit.SqlAsync("select coalesce(string_agg(id::text || name, ',' order by id), '') from area"))! + (string)(await kit.SqlAsync("select coalesce(string_agg(id::text || name, ',' order by id), '') from label"))!
            + await kit.SqlAsync("select count(*) from item_share") + await kit.SqlAsync("select count(*) from item_label");
        var before = await PrintAsync();
        var t = ben.Token;

        Assert.False((await RunAsync(kit, t, Svc<DeleteItem>(kit), new ItemVersion(solo, 1))).Ok);
        Assert.False((await RunAsync(kit, t, Svc<DeleteItems>(kit), new BulkInput([solo, other, list]))).Value.Changed > 0);
        Assert.False((await RunAsync(kit, t, Svc<DeleteLine>(kit), line)).Ok);
        Assert.False((await RunAsync(kit, t, Svc<DeleteArea>(kit), area)).Ok);
        Assert.False((await RunAsync(kit, t, Svc<DeleteLabel>(kit), label)).Ok);
        Assert.False((await RunAsync(kit, t, Svc<SaveArea>(kit), new AreaInput(area, "Renamed", "home", false))).Ok);
        Assert.False((await RunAsync(kit, t, Svc<SaveLabel>(kit), new LabelInput(label, "Renamed", 2, false))).Ok);
        Assert.False((await RunAsync(kit, t, Svc<SetItemLabels>(kit), new ItemLabelsInput(solo, [label]))).Ok);
        Assert.False((await RunAsync(kit, t, Svc<AddLine>(kit), new LineInput(list, "Sneaked in"))).Ok);
        Assert.False((await RunAsync(kit, t, Svc<AssignItems>(kit), new BulkInput([solo, other], ben.Id))).Value.Changed > 0);
        Assert.False((await RunAsync(kit, t, Svc<UnshareItem>(kit), new UnshareInput(solo, 1, [anna.Id]))).Ok);
        Assert.Equal(before, await PrintAsync());

        // the person an item is only shared with may not delete it, nor take people away from it (only the owner does)
        Assert.False((await RunAsync(kit, t, Svc<DeleteItem>(kit), new ItemVersion(shared, 1))).Ok);
        Assert.Equal(403, (await RunAsync(kit, t, Svc<UnshareItem>(kit), new UnshareInput(shared, 1, [ben.Id]))).Error!.Status);
        Assert.Equal(before, await PrintAsync());

        // control: the owner takes Ben away from her item, and he no longer sees it
        Assert.True((await RunAsync(kit, anna.Token, Svc<UnshareItem>(kit), new UnshareInput(shared, 1, [ben.Id]))).Ok);
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item_share where item_id = $1", shared));
    }

    [Fact]
    public async Task update_item_says_403_when_a_person_an_item_is_only_shared_with_names_an_area()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "member");
        var ben = await kit.AddPersonAsync("ben", "member");
        Guid shared = Guid.CreateVersion7(), area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, 'Anna shared with Ben')", shared, anna.Id);
        await kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", shared, ben.Id);
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Bens area', 'home')", area, ben.Id);
        var r = await RunAsync(kit, ben.Token, Svc<UpdateItem>(kit), new UpdateItemInput(shared, 1, AreaId: area));
        Assert.Equal(403, r.Error!.Status);
        Assert.Equal("item.owner_only", r.Error.Code);
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item where id = $1 and area_id is not null", shared));
        Assert.True((await RunAsync(kit, ben.Token, Svc<UpdateItem>(kit), new UpdateItemInput(shared, 1, Title: "Ben retitled"))).Ok);       // the other fields he may change
    }
}
