using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Data;
using Todo.Services;

namespace Todo.Tests;

/// <summary><see cref="ReadBoard"/> against PostgreSQL: what each view holds, and that another person's private item never comes, not through a view, a search or a filter.</summary>
public class BoardReadTests
{
    private static async Task<BoardView> ReadAsync(AppKit kit, string token, BoardQuery query)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        var result = await rs.Run(scope.ServiceProvider.GetRequiredService<ReadBoard>(), query, default);
        Assert.True(result.Ok);
        return result.Value;
    }

    private static async Task<Guid> ItemAsync(AppKit kit, string title, Guid? owner = null, int? due = null, Guid? area = null, Guid? assignee = null)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, area_id, assignee_id, due_on) values ($1, $2, $3, $4, $5, current_date + $6::int)", id, owner, title, area, assignee, due);
        return id;
    }

    private static string Titles(BoardView v) => string.Join(",", v.Rows.Select(r => r.Item.Title + (r.Done is null ? "" : "*")).Order(StringComparer.Ordinal));

    [Fact]
    public async Task Each_view_holds_its_rows_and_done_today_stays_where_it_belongs()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        await ItemAsync(kit, "inbox");
        await ItemAsync(kit, "late", due: -3);
        await ItemAsync(kit, "today", due: 0);
        await ItemAsync(kit, "tomorrow", due: 1);
        await ItemAsync(kit, "week later", due: 8);
        var done = await ItemAsync(kit, "done", due: 0);
        await kit.SqlAsync("update item set state = 'done' where id = $1", done);
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date, now(), 'tap')", Guid.CreateVersion7(), done, anna);

        Assert.Equal("inbox", Titles(await ReadAsync(kit, token, new BoardQuery("inbox"))));
        Assert.Equal("done*,late,today,tomorrow", Titles(await ReadAsync(kit, token, new BoardQuery("today"))));
        Assert.Equal("tomorrow,week later", Titles(await ReadAsync(kit, token, new BoardQuery("next"))));
        var all = await ReadAsync(kit, token, new BoardQuery("all"));
        Assert.Equal("done*,inbox,late,today,tomorrow,week later", Titles(all));
        Assert.Equal((1, 2), (all.Inbox, all.TodayOpen));
        Assert.Equal("week later", Titles(await ReadAsync(kit, token, new BoardQuery("inbox", Words: "week"))));      // a search looks through everything
        Assert.Equal("late,week later", Titles(await ReadAsync(kit, token, new BoardQuery("today", Day: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30), Words: "late"))));
    }

    [Fact]
    public async Task Another_persons_private_item_never_comes()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, _) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $2, 'Own', 'home')", area, anna);
        var secret = await ItemAsync(kit, "secret", anna, due: 0, area: area, assignee: anna);
        var label = Guid.CreateVersion7();
        await kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, null, 'shared', 1)", label);
        await kit.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2)", secret, label);
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, source) values ($1, $2, $3, current_date, now(), 'tap')", Guid.CreateVersion7(), secret, anna);

        foreach (var q in new BoardQuery[] { new("today"), new("all"), new("next"), new("inbox"), new("all", Words: "secret"), new("all", Persons: [anna]), new("all", Areas: [area]), new("all", Labels: [label]) })
        {
            var view = await ReadAsync(kit, ben, q);
            Assert.Empty(view.Rows);
            Assert.DoesNotContain(view.RowLabels, l => l.ItemId == secret);
            Assert.DoesNotContain(view.Areas, a => a.Id == area);
        }
    }
}
