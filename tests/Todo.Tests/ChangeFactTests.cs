using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Services;

namespace Todo.Tests;

/// <summary><see cref="ChangeFact"/> against PostgreSQL: one fact of an item changes, the rest stays; who may and who may not.</summary>
public class ChangeFactTests
{
    private static async Task<Result<Guid>> ChangeAsync(AppKit kit, string token, Guid id, string field, string? value)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        return await rs.Run(scope.ServiceProvider.GetRequiredService<ChangeFact>(), new FactInput(id, field, value), default);
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title = "Thing")
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title) values ($1, $2, $3)", id, owner, title);
        return id;
    }

    /// <summary>The facts as one line: title|note|rule|starts|due|time, days as an offset from today.</summary>
    private static async Task<string> FactsAsync(AppKit kit, Guid id) => (string)(await kit.SqlAsync("""
        select concat_ws('|', title, note, coalesce(rule_n::text || ' ' || rule_unit || ' ' || rule_kind, 'once'), coalesce((starts_on - current_date)::text, '-'), coalesce((due_on - current_date)::text, '-'),
               coalesce(to_char(due_time, 'HH24:MI'), '-')) from item where id = $1
        """, id))!;

    private static string Day(int from) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(from).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Each_fact_changes_alone_and_quick_posts_follow_each_other()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, anna);

        Assert.True((await ChangeAsync(kit, token, id, "title", "Two\r\nlines\nhere")).Ok);
        Assert.True((await ChangeAsync(kit, token, id, "note", "Some note")).Ok);
        Assert.Equal("Two lines here|Some note|once|-|-|-", await FactsAsync(kit, id));
        Assert.True((await ChangeAsync(kit, token, id, "note", null)).Ok);
        // a time without a day sets today
        Assert.True((await ChangeAsync(kit, token, id, "time", "08:30")).Ok);
        Assert.Equal("Two lines here||once|-|0|08:30", await FactsAsync(kit, id));
        Assert.True((await ChangeAsync(kit, token, id, "time", "")).Ok);
        Assert.Equal("Two lines here||once|-|0|-", await FactsAsync(kit, id));
        Assert.True((await ChangeAsync(kit, token, id, "day", Day(3))).Ok);
        Assert.True((await ChangeAsync(kit, token, id, "time", "17:00")).Ok);
        Assert.True((await ChangeAsync(kit, token, id, "day", "")).Ok);
        Assert.Equal("Two lines here||once|-|-|-", await FactsAsync(kit, id));
        Assert.Equal(9, await kit.SqlAsync("select version from item where id = $1", id));

        foreach (var (field, value) in new[] { ("title", ""), ("title", new string('x', 201)), ("day", "tomorrow"), ("time", "25:00"), ("repeat", "3-day"), ("priority", "1") })
            Assert.Equal(ErrorKind.Invalid, (await ChangeAsync(kit, token, id, field, value)).Error!.Kind);
        Assert.Equal(9, await kit.SqlAsync("select version from item where id = $1", id));
    }

    [Fact]
    public async Task A_longer_imported_note_does_not_block_the_other_facts()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, anna, new string('t', 200));
        // the database counts characters, the form UTF-16 units: an imported note of 1500 such signs is 3000 to the form
        var long_ = string.Concat(Enumerable.Repeat("\U0001F600", 1500));
        await kit.SqlAsync("update item set note = $2 where id = $1", id, long_);
        Assert.True((await ChangeAsync(kit, token, id, "day", Day(1))).Ok);
        Assert.True((await ChangeAsync(kit, token, id, "title", "Short")).Ok);
        Assert.Equal(1500, await kit.SqlAsync("select length(note) from item where id = $1", id));
        Assert.Equal(ErrorKind.Invalid, (await ChangeAsync(kit, token, id, "note", new string('n', 2001))).Error!.Kind);
        Assert.True((await ChangeAsync(kit, token, id, "note", "short")).Ok);
    }

    [Fact]
    public async Task A_repeat_starts_on_the_due_day_and_once_keeps_the_next_due_day()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, anna);
        Assert.True((await ChangeAsync(kit, token, id, "repeat", "2-week")).Ok);
        Assert.Equal("Thing||2 week every|0|-|-", await FactsAsync(kit, id));
        Assert.Equal(ErrorKind.Invalid, (await ChangeAsync(kit, token, id, "day", "")).Error!.Kind);
        Assert.True((await ChangeAsync(kit, token, id, "day", Day(2))).Ok);
        Assert.Equal("Thing||2 week every|2|-|-", await FactsAsync(kit, id));
        // done once: the next due day is two weeks after the first
        await kit.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, due_on, source) values ($1, $2, $3, current_date + 2, now(), current_date + 2, 'tap')", Guid.CreateVersion7(), id, anna);
        Assert.True((await ChangeAsync(kit, token, id, "repeat", "once")).Ok);
        Assert.Equal("Thing||once|-|16|-", await FactsAsync(kit, id));
        foreach (var (repeat, rule) in new[] { ("1-day", "1 day every"), ("1-week", "1 week every"), ("1-month", "1 month every"), ("12-month", "12 month every") })
        {
            var other = await ItemAsync(kit, anna);
            await kit.SqlAsync("update item set due_on = current_date + 5 where id = $1", other);
            Assert.True((await ChangeAsync(kit, token, other, "repeat", repeat)).Ok);
            Assert.Equal($"Thing||{rule}|5|-|-", await FactsAsync(kit, other));
        }
    }

    [Fact]
    public async Task A_shared_private_item_keeps_owner_and_area_and_another_persons_private_item_and_a_step_are_not_found()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, annaToken) = await kit.AddPersonAsync("anna", "admin");
        var (ben, benToken) = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Own')", area, anna);
        var id = await ItemAsync(kit, anna);
        await kit.SqlAsync("update item set area_id = $2 where id = $1", id, area);

        Assert.Equal(ErrorKind.NotFound, (await ChangeAsync(kit, benToken, id, "title", "Mine now")).Error!.Kind);
        Assert.Equal("Thing||once|-|-|-", await FactsAsync(kit, id));
        await kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", id, ben);
        Assert.True((await ChangeAsync(kit, benToken, id, "title", "Ours")).Ok);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and owner_id = $2 and area_id = $3 and title = 'Ours'", id, anna, area));

        var step = Guid.CreateVersion7();
        var project = await ItemAsync(kit, anna, "Shed");
        await kit.SqlAsync("update item set holds = 'project' where id = $1", project);
        await kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'Sand', 1)", step, anna, project);
        Assert.Equal(ErrorKind.NotFound, (await ChangeAsync(kit, annaToken, step, "title", "x")).Error!.Kind);
        Assert.Equal(ErrorKind.Invalid, (await ChangeAsync(kit, annaToken, project, "repeat", "1-week")).Error!.Kind);
    }

    [Fact]
    public async Task A_member_without_the_right_to_write_changes_nothing()
    {
        await using var kit = await AppKit.StartAsync(background: false, options: o => o with { Roles = [o.Roles[0], new("member", new Base.Core.Localized("Member", "Mitglied"), ["items.read"])] });
        var (_, token) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, null);
        Assert.Equal(ErrorKind.Forbidden, (await ChangeAsync(kit, token, id, "title", "x")).Error!.Kind);
        Assert.Equal("Thing||once|-|-|-", await FactsAsync(kit, id));
    }
}
