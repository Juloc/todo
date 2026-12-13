using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Services;

namespace Todo.Tests;

/// <summary>The list "All" as a service (<see cref="ListItems"/>): the page size is checked, the offset of the in-memory orders cannot throw, the chips count what the list shows, and the head's late number is over all items.</summary>
public class ListReadTests
{
    private static async Task<Result<ItemList>> ListAsync(AppKit kit, string token, ItemsQuery query)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        return await rs.Run(scope.ServiceProvider.GetRequiredService<ListItems>(), query, default);
    }

    private static async Task<Guid> TaskAsync(AppKit kit, string title, string extra = "", params object?[] args)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync($"insert into item (id, owner_id, title{(extra.Length > 0 ? ", " + extra.Split('=')[0] : "")}) values ($1, null, $2{(extra.Length > 0 ? ", " + extra.Split('=')[1] : "")})", [id, title, .. args]);
        return id;
    }

    [Fact]
    public async Task A_page_size_outside_one_to_the_maximum_is_a_validation_error_never_an_exception()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        await TaskAsync(kit, "One");
        foreach (var limit in new[] { -1, 0, PageRequest.MaxLimit + 1, 100000 })
            foreach (var sort in new[] { "due", "title" })
            {
                var r = await ListAsync(kit, token, new ItemsQuery(Limit: limit, Sort: sort));
                Assert.False(r.Ok);
                Assert.Equal("invalid", r.Error!.Code);
            }
        Assert.True((await ListAsync(kit, token, new ItemsQuery(Limit: PageRequest.MaxLimit))).Ok);
    }

    [Fact]
    public async Task An_offset_past_the_end_of_an_in_memory_order_gives_an_empty_page()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        for (var k = 0; k < 3; k++) await TaskAsync(kit, "Task " + k);
        var r = await ListAsync(kit, token, new ItemsQuery("250", 50, Sort: "due"));
        Assert.True(r.Ok);
        Assert.Empty(r.Value.Items.Items);
        Assert.Null(r.Value.Items.Next);
    }

    [Fact]
    public async Task The_default_order_pages_by_the_number_of_rows_already_shown()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        for (var k = 0; k < 7; k++) await TaskAsync(kit, "Task " + k);
        var first = (await ListAsync(kit, token, new ItemsQuery(Limit: 5))).Value;
        Assert.Equal(5, first.Items.Items.Count);
        Assert.Equal("5", first.Items.Next);
        var second = (await ListAsync(kit, token, new ItemsQuery("5", 5))).Value;
        Assert.Equal(2, second.Items.Items.Count);
        Assert.Null(second.Items.Next);
    }

    [Fact]
    public async Task An_area_chip_counts_what_the_list_shows_not_the_done_items_of_earlier_days()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        for (var k = 0; k < 3; k++) await TaskAsync(kit, "Open " + k, "area_id=$3", area);
        for (var k = 0; k < 5; k++) await TaskAsync(kit, "Done " + k, "area_id=$3", area);
        await kit.SqlAsync("update item set state = 'done' where title like 'Done %'");
        var list = (await ListAsync(kit, token, new ItemsQuery())).Value;
        Assert.Equal(3, list.AreaCounts![area]);
        Assert.Equal(3, list.Items.Items.Count);
    }

    [Fact]
    public async Task The_late_number_counts_all_items_not_only_the_page()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        for (var k = 0; k < 4; k++) await TaskAsync(kit, "Late " + k, "due_on=current_date - 3");
        await TaskAsync(kit, "Later", "due_on=current_date + 5");
        var list = (await ListAsync(kit, token, new ItemsQuery(Limit: 2, Sort: "title"))).Value;
        Assert.Equal(2, list.Items.Items.Count);
        Assert.Equal(4, list.Late);
    }
}
