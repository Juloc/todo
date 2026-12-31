using System.Net;

namespace Todo.Tests;

/// <summary>Marking several tasks: whose rows can be marked, what a marked act may change, and the Undo of its one notice.</summary>
public class MarkingTests
{
    private static async Task<(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben)> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return (kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"));
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date)", id, owner, title);
        return id;
    }

    private static async Task<Guid> SharedAsync(AppKit kit, Guid owner, Guid with, string title)
    {
        var id = await ItemAsync(kit, owner, title);
        await kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", id, with);
        return id;
    }

    private static string Cookies(HttpResponseMessage r) => Uri.UnescapeDataString(string.Join(";", r.Headers.TryGetValues("Set-Cookie", out var v) ? v : []));

    private static async Task<long> MsAsync(AppKit kit, string sql) => Convert.ToInt64(await kit.SqlAsync(sql));

    [Theory]
    [InlineData("/")]
    [InlineData("/areas")]
    [InlineData("/persons")]
    public async Task A_row_of_the_persons_own_or_the_household_can_be_marked_and_another_persons_private_one_cannot(string page)
    {
        var (kit, anna, ben) = await StartAsync();
        await using var _ = kit;
        var mine = await ItemAsync(kit, anna.Id, "Anna's own");
        var house = await ItemAsync(kit, null, "For the house");
        var theirs = await SharedAsync(kit, ben.Id, anna.Id, "Ben's, shared");

        var html = await (await kit.Client.SendAsync(kit.Get(page == "/persons" ? $"/persons?t={anna.Id}" : page, anna.Token))).Content.ReadAsStringAsync();
        if (page == "/persons") html += await (await kit.Client.SendAsync(kit.Get("/persons?t=none", anna.Token))).Content.ReadAsStringAsync()
            + await (await kit.Client.SendAsync(kit.Get("/persons", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains($"form=\"bulk\" name=\"id\" value=\"{mine}\"", html);
        Assert.Contains($"form=\"bulk\" name=\"id\" value=\"{house}\"", html);
        Assert.DoesNotContain($"name=\"id\" value=\"{theirs}\"", html);
        Assert.Contains("data-select-form=\"bulk\"", html);
        Assert.Contains("href=\"/items/bulk/move?next=", html);
    }

    [Theory]
    [InlineData("done")]
    [InlineData("delete")]
    public async Task A_marked_act_never_changes_another_persons_private_item(string act)
    {
        var (kit, anna, ben) = await StartAsync();
        await using var _ = kit;
        var mine = await ItemAsync(kit, anna.Id, "Anna's own");
        var theirs = await SharedAsync(kit, ben.Id, anna.Id, "Ben's, shared");

        await kit.PostAsync("/items/bulk", anna.Token, ("marked", "1"), ("do", act), ("id", mine.ToString()), ("id", theirs.ToString()));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and (state = 'done' or deleted_at is not null)", mine));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and state = 'open' and deleted_at is null", theirs));
    }

    [Fact]
    public async Task The_notice_of_a_marked_done_takes_all_ticks_back()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var one = await ItemAsync(kit, anna.Id, "One");
        var two = await ItemAsync(kit, null, "Two");

        var done = await kit.PostAsync("/items/bulk", anna.Token, ("marked", "1"), ("do", "done"), ("id", one.ToString()), ("id", two.ToString()));
        Assert.Contains("/items/bulk-undo?done=", Cookies(done));
        var at = await MsAsync(kit, "select (extract(epoch from max(done_at)) * 1000)::bigint from completion");

        var back = await kit.PostAsync($"/items/bulk-undo?done={at}&next=%2F", anna.Token);
        Assert.Equal(HttpStatusCode.SeeOther, back.StatusCode);
        Assert.Equal(2L, await kit.SqlAsync("select count(*) from item where state = 'open'"));
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from completion"));
    }

    [Fact]
    public async Task The_notice_of_a_marked_move_person_and_area_gives_back_what_the_items_had()
    {
        var (kit, anna, ben) = await StartAsync();
        await using var _ = kit;
        var id = await ItemAsync(kit, null, "For the house");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await kit.SqlAsync("update item set due_time = '08:30', rule_kind = 'every', rule_n = 1, rule_unit = 'week', starts_on = current_date, due_on = null where id = $1", id);
        await kit.SqlAsync("insert into item_rotation (item_id, user_id, sort) values ($1, $2, 0), ($1, $3, 1)", id, ben.Id, anna.Id);
        const string had = "select concat_ws('|', starts_on - current_date, due_time, area_id, assignee_id, (select string_agg(user_id::text, ',' order by sort) from item_rotation where item_id = item.id)) from item where id = $1";
        var before = await kit.SqlAsync(had, id);

        var later = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(9).ToString("yyyy-MM-dd");
        foreach (var (act, field, value) in new[] { ("move", "day", later), ("person", "person", ben.Id.ToString()), ("area", "area", area.ToString()) })
        {
            var posted = await kit.PostAsync($"/items/bulk/{act}?id={id}", anna.Token, ("id", id.ToString()), (field, value));
            Assert.Contains("/items/bulk-undo?at=", Cookies(posted));
            Assert.NotEqual(before, await kit.SqlAsync(had, id));
            var at = await MsAsync(kit, "select (extract(epoch from max(at)) * 1000)::bigint from bulk_before");

            await kit.PostAsync($"/items/bulk-undo?at={at}&next=%2F", anna.Token);
            Assert.Equal(before, await kit.SqlAsync(had, id));
        }
    }

    [Fact]
    public async Task An_item_changed_since_the_act_and_another_persons_act_are_left_alone()
    {
        var (kit, anna, ben) = await StartAsync();
        await using var _ = kit;
        var id = await ItemAsync(kit, null, "For the house");
        var later = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(9).ToString("yyyy-MM-dd");
        await kit.PostAsync($"/items/bulk/move?id={id}", anna.Token, ("id", id.ToString()), ("day", later));
        var at = await MsAsync(kit, "select (extract(epoch from max(at)) * 1000)::bigint from bulk_before");

        await kit.PostAsync($"/items/bulk-undo?at={at}&next=%2F", ben.Token);
        Assert.Equal(later, await kit.SqlAsync("select to_char(due_on, 'YYYY-MM-DD') from item where id = $1", id));
        await kit.SqlAsync("update item set version = version + 1 where id = $1", id);
        await kit.PostAsync($"/items/bulk-undo?at={at}&next=%2F", anna.Token);
        Assert.Equal(later, await kit.SqlAsync("select to_char(due_on, 'YYYY-MM-DD') from item where id = $1", id));
    }

    [Fact]
    public async Task Select_in_a_tasks_window_leads_back_with_that_card_marked()
    {
        var (kit, anna, _) = await StartAsync();
        await using var _ = kit;
        var mine = await ItemAsync(kit, anna.Id, "Anna's own");

        var window = await (await kit.Client.SendAsync(kit.Get($"/items/{mine}/window?from=%2F%3Fmore%3Dx", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains($"href=\"/?more=x&amp;mark={mine}#item-{mine}\"", window);
        var list = await (await kit.Client.SendAsync(kit.Get($"/?more=x&mark={mine}", anna.Token))).Content.ReadAsStringAsync();
        Assert.Matches($"value=\"{mine}\"[^>]* checked", list);
    }

}
