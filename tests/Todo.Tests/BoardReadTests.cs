using Base.Service;
using System.Net;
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
        Assert.Equal(new BoardCounts(1, 2, 2, 5), all.Counts);
        Assert.Equal("week later", Titles(await ReadAsync(kit, token, new BoardQuery("inbox", Words: "week"))));      // a search looks through everything
        Assert.Equal("late,week later", Titles(await ReadAsync(kit, token, new BoardQuery("today", Day: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30), Words: "late"))));
    }

    [Fact]
    public async Task The_menus_numbers_are_the_open_rows_of_each_list_of_everything_the_reader_sees()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, _) = await kit.AddPersonAsync("ben", "member");
        await ItemAsync(kit, "inbox");
        await ItemAsync(kit, "late", due: -3);
        await ItemAsync(kit, "bens today", due: 0, assignee: ben);
        await ItemAsync(kit, "tomorrow", due: 1);
        await ItemAsync(kit, "far", due: 40);
        await ItemAsync(kit, "bens secret", ben, due: 0);
        await ItemAsync(kit, "bens secret idea", ben);
        var paused = await ItemAsync(kit, "paused", due: 0);
        await kit.SqlAsync("update item set paused = true where id = $1", paused);
        await kit.SqlAsync("insert into item (id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, 'chore now', 'every', 1, 'week', current_date), ($2, 'chore later', 'every', 1, 'week', current_date + 4)", Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var (title, due) in new[] { ("project now", 0), ("project later", 3) })
        {
            var project = await ItemAsync(kit, title, due: due);
            await kit.SqlAsync("update item set holds = 'project' where id = $1", project);
            await kit.SqlAsync("insert into item (id, parent_id, title, position) values ($1, $2, 'one', 1), ($3, $2, 'two', 2)", Guid.CreateVersion7(), project, Guid.CreateVersion7());
        }

        var views = new Dictionary<string, BoardView>();
        foreach (var name in ReadBoard.Views) views[name] = await ReadAsync(kit, token, new BoardQuery(name));
        int Open(string view) => views[view].Rows.Count(r => r.Done is null);
        var today = views["today"].Today;
        var expected = new BoardCounts(Open("inbox"), views["today"].Rows.Count(r => r.Done is null && r.Due <= today), Open("next"), Open("all"));
        Assert.Equal(new BoardCounts(1, 4, 4, 10), expected);
        Assert.All(views.Values, v => Assert.Equal(expected, v.Counts));
        Assert.Equal(expected, (await ReadAsync(kit, token, new BoardQuery("all", Words: "far", Persons: [anna]))).Counts);
    }

    [Fact]
    public async Task The_columns_fill_the_window_and_dates_have_no_year_and_no_full_stops()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        await ItemAsync(kit, "far", due: 40);
        kit.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var response = await kit.Client.SendAsync(kit.Get("/items", token));
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("gcols-box fill", html);
        var far = DateTime.UtcNow.Date.AddDays(40);
        Assert.Contains(far.ToString("ddd, d MMM", System.Globalization.CultureInfo.InvariantCulture), html);
        Assert.DoesNotContain(far.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture), html);
    }

    [Fact]
    public async Task Areas_come_in_their_own_order_then_by_name()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        foreach (var (name, owner, sort) in new (string, Guid?, int)[] { ("b own", anna, 0), ("c", null, 0), ("a late", null, 2), ("z early", anna, 1) })
            await kit.SqlAsync("insert into area (id, owner_id, name, sort) values ($1, $2, $3, $4)", Guid.CreateVersion7(), owner, name, sort);
        string[] wanted = ["b own", "c", "z early", "a late"];
        Assert.Equal(wanted, (await ReadAsync(kit, token, new BoardQuery("all"))).Areas.Select(a => a.Name));

        await using var scope = kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        var listed = await rs.Run(scope.ServiceProvider.GetRequiredService<ListAreas>(), new None(), default);
        Assert.Equal(wanted, listed.Value.Select(a => a.Name));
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

    [Fact]
    public async Task With_more_open_items_than_the_cap_the_inbox_the_search_and_the_filters_still_find_theirs()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, _) = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) select gen_random_uuid(), null, 'dated ' || g, current_date + 30 from generate_series(1, $1) g", ReadToday.Cap + 5);
        await ItemAsync(kit, "undated needle");
        await ItemAsync(kit, "area needle", area: area);
        await ItemAsync(kit, "secret needle", owner: ben);
        var chore = await ItemAsync(kit, "chore needle");
        await kit.SqlAsync("update item set rule_kind = 'every', rule_n = 1, rule_unit = 'day', starts_on = current_date where id = $1", chore);

        var inbox = await ReadAsync(kit, token, new BoardQuery("inbox"));
        Assert.Equal("undated needle", Titles(inbox));
        Assert.False(inbox.Capped);
        Assert.Equal("area needle,chore needle,undated needle", Titles(await ReadAsync(kit, token, new BoardQuery("all", Words: "needle"))));
        Assert.Equal("area needle", Titles(await ReadAsync(kit, token, new BoardQuery("all", Areas: [area]))));
        var today = await ReadAsync(kit, token, new BoardQuery("today"));
        Assert.Equal("chore needle", Titles(today));
        var filtered = await ReadAsync(kit, token, new BoardQuery("all", Words: "nothing has this", Areas: [area]));
        Assert.Empty(filtered.Rows);
        foreach (var view in new[] { inbox, today, filtered }) Assert.Equal((1, 1), (view.Counts.Inbox, view.Counts.Today));
    }

    [Fact]
    public async Task The_label_filter_of_a_days_list_asks_the_projects_labels_for_its_next_step()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var label = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, null, 'house', 1), ($2, null, 'step only', 2)", label, other);
        foreach (var (title, due) in new[] { ("now", 0), ("later", 3) })
        {
            var project = await ItemAsync(kit, title + " project", due: due);
            var step = Guid.CreateVersion7();
            await kit.SqlAsync("update item set holds = 'project' where id = $1", project);
            await kit.SqlAsync("insert into item (id, owner_id, title, parent_id, position) values ($1, null, $2, $3, 1)", step, title + " step", project);
            await kit.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2), ($3, $4)", project, label, step, other);
        }
        Assert.Equal("now step", Titles(await ReadAsync(kit, token, new BoardQuery("today", Labels: [label]))));
        Assert.Equal("later step", Titles(await ReadAsync(kit, token, new BoardQuery("next", Labels: [label]))));
        Assert.Empty((await ReadAsync(kit, token, new BoardQuery("today", Labels: [other]))).Rows);
    }
}

/// <summary>The lists, the task window and a capture with a day or time chosen beside the words, over the wire.</summary>
public class BoardPageTests
{
    private static async Task<string> PageAsync(AppKit kit, string path, string token)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date)", id, owner, title);
        return id;
    }

    [Fact]
    public async Task Another_persons_private_window_is_not_found_and_a_member_sees_the_acts_of_their_own()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var secret = await ItemAsync(kit, anna.Id, "Private errand");
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{secret}/window", ben.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/items/{secret}/window", ben.Token, ("do", "add"), ("title", "x"))).StatusCode);
        Assert.Contains("form=\"win-done\"", await PageAsync(kit, $"/items/{secret}/window", anna.Token));
        foreach (var path in new[] { "/", "/inbox", "/upcoming", "/items", "/items?by=area", "/items?by=person", "/items?q=errand", $"/items?person={anna.Id}" })
            Assert.DoesNotContain("Private errand", await PageAsync(kit, path, ben.Token));
    }

    [Fact]
    public async Task A_member_who_may_only_read_sees_no_act()
    {
        await using var kit = await AppKit.StartAsync(background: false, options: o => o with { Roles = [o.Roles[0], new("member", new Base.Core.Localized("Member", "Mitglied"), ["items.read"])] });
        var ben = await kit.AddPersonAsync("ben", "member");
        var item = await ItemAsync(kit, null, "Water the plants");
        foreach (var path in new[] { "/", $"/items/{item}/window" })
        {
            var html = await PageAsync(kit, path, ben.Token);
            Assert.Contains("Water the plants", html);
            foreach (var act in new[] { $"/items/{item}/done", $"/items/{item}/delete", $"/items/{item}/edit", "href=\"#quick-add\"", "data-qa-add" }) Assert.DoesNotContain(act, html);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync($"/items/{item}/window", ben.Token, ("do", "add"), ("title", "x"))).StatusCode);
    }

    [Fact]
    public async Task A_line_is_added_and_ticked_in_the_window_which_stays()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var list = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, holds) values ($1, null, 'Weekly shop', 'checklist')", list);
        var added = await kit.PostAsync($"/items/{list}/window", anna.Token, ("do", "add"), ("title", "Milk"));
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Contains("Milk", await added.Content.ReadAsStringAsync());
        var line = (Guid)(await kit.SqlAsync("select id from item where parent_id = $1", list))!;
        Assert.Equal(HttpStatusCode.OK, (await kit.PostAsync($"/items/{list}/window", anna.Token, ("do", "tick"), ("line", line.ToString()))).StatusCode);
        Assert.Equal("done", await kit.SqlAsync("select state from item where id = $1", line));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/items/{list}/window", anna.Token, ("do", "tick"), ("line", Guid.CreateVersion7().ToString()))).StatusCode);
    }

    [Theory]
    [InlineData("Bins tomorrow 18:00", "2026-12-30", "", "2026-12-30", "18:00:00")]
    [InlineData("Bins tomorrow 18:00", "", "07:30", "", "07:30:00")]
    public async Task A_day_or_time_chosen_beside_the_words_replaces_what_they_say(string text, string day, string time, string wantDay, string wantTime)
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/capture", anna.Token, ("text", text), ("day", day), ("time", time), ("next", "/"))).StatusCode);
        Assert.Equal("Bins", await kit.SqlAsync("select title from item"));
        Assert.Equal(wantTime, (await kit.SqlAsync("select due_time::text from item"))!.ToString());
        if (wantDay.Length > 0) Assert.Equal(wantDay, (await kit.SqlAsync("select due_on::text from item"))!.ToString());
        else Assert.Equal(1L, (long)(await kit.SqlAsync("select count(*) from item where due_on > current_date - 1"))!);
    }

    [Fact]
    public async Task The_column_of_a_plus_fills_only_what_the_words_leave_out()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await kit.PostAsync("/capture", anna.Token, ("text", "Rake"), ("area", area.ToString()), ("colday", "2026-12-30"), ("next", "/"));
        await kit.PostAsync("/capture", anna.Token, ("text", "Mow 2026-12-31"), ("colday", "2026-12-30"), ("next", "/"));
        Assert.Equal("2026-12-30", await kit.SqlAsync("select due_on::text from item where title = 'Rake' and area_id = $1", area));
        Assert.Equal("2026-12-31", await kit.SqlAsync("select due_on::text from item where title = 'Mow'"));
    }

    [Fact]
    public async Task The_own_column_stays_private_another_persons_gives_it_to_them_and_the_households_to_nobody()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var own = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Own')", own, anna.Id);
        await kit.PostAsync("/capture", anna.Token, ("text", "Mine"), ("person", anna.Id.ToString()), ("next", "/"));
        await kit.PostAsync("/capture", anna.Token, ("text", "His"), ("person", ben.Id.ToString()), ("next", "/"));
        await kit.PostAsync("/capture", anna.Token, ("text", "Ours"), ("household", "1"), ("area", own.ToString()), ("next", "/"));
        await kit.PostAsync("/capture", anna.Token, ("text", "Also ours #Own"), ("household", "1"), ("next", "/"));
        Assert.Equal(anna.Id, await kit.SqlAsync("select owner_id from item where title = 'Mine' and assignee_id is null"));
        Assert.Equal(ben.Id, await kit.SqlAsync("select assignee_id from item where title = 'His' and owner_id is null"));
        Assert.Equal(2L, (long)(await kit.SqlAsync("select count(*) from item where title in ('Ours', 'Also ours #Own') and owner_id is null and assignee_id is null and area_id is null"))!);
    }

    [Theory]
    [InlineData("Dentist tomorrow 10:00", "noday", null, null)]
    [InlineData("Dentist tomorrow 10:00", "notime", "tomorrow", null)]
    public async Task A_field_cleared_by_hand_wins_over_the_words(string text, string flag, string? day, string? time)
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        await kit.PostAsync("/capture", anna.Token, ("text", text), ("day", ""), ("time", ""), (flag, "1"), ("colday", "2026-12-30"), ("next", "/"));
        Assert.Equal("Dentist", await kit.SqlAsync("select title from item"));
        Assert.Equal(day is null ? 1L : 0L, (long)(await kit.SqlAsync("select count(*) from item where due_on is null"))!);
        Assert.Equal(time is null ? 1L : 0L, (long)(await kit.SqlAsync("select count(*) from item where due_time is null"))!);
    }

    [Fact]
    public async Task A_tick_is_taken_back_and_a_delete_is_undone()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var item = await ItemAsync(kit, null, "Water the plants");
        var cid = Guid.CreateVersion7();
        await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", cid.ToString()), ("next", "/"));
        Assert.Contains($"/completions/{cid}/remove", await PageAsync(kit, "/", anna.Token));
        await kit.PostAsync($"/completions/{cid}/remove", anna.Token, ("next", "/"));
        Assert.DoesNotContain($"/completions/{cid}/remove", await PageAsync(kit, "/", anna.Token));

        var version = (int)(await kit.SqlAsync("select version from item where id = $1", item))!;
        await kit.PostAsync($"/items/{item}/delete", anna.Token, ("version", version.ToString()), ("next", "/"));
        Assert.DoesNotContain("Water the plants", await PageAsync(kit, "/", anna.Token));
        await kit.PostAsync($"/items/restore?id={item}&next=%2F", anna.Token);
        Assert.Contains("Water the plants", await PageAsync(kit, "/", anna.Token));
    }

    [Fact]
    public async Task The_plus_without_script_carries_its_column_and_the_form_preselects_only_what_the_person_may_see()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        var secret = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Geheimraum')", secret, ben.Id);
        await ItemAsync(kit, anna.Id, "mine");
        await ItemAsync(kit, null, "ours");
        var his = await ItemAsync(kit, null, "his");
        await kit.SqlAsync("update item set assignee_id = $1, area_id = $2 where id = $3", ben.Id, area, his);

        var people = await PageAsync(kit, "/?by=person", anna.Token);
        Assert.Contains("&amp;who=mine\"", people);
        Assert.Contains("&amp;who=household\"", people);
        Assert.Contains($"&amp;who={ben.Id}\"", people);
        Assert.Contains($"&amp;who=mine&amp;area={area}\"", await PageAsync(kit, "/?by=area", anna.Token));

        static string Selected(string value) => $"<option value=\"{value}\"[^>]* selected";
        Assert.Matches(Selected("mine"), await PageAsync(kit, "/items/new?kind=task&who=mine", anna.Token));
        Assert.Matches(Selected(ben.Id.ToString()), await PageAsync(kit, $"/items/new?who={ben.Id}", anna.Token));
        Assert.Matches(Selected(area.ToString()), await PageAsync(kit, $"/items/new?who=mine&area={area}", anna.Token));
        var foreign = await PageAsync(kit, $"/items/new?who={Guid.CreateVersion7()}&area={secret}", anna.Token);
        Assert.Matches(Selected("household"), foreign);
        Assert.DoesNotContain(secret.ToString(), foreign);
        Assert.Matches(Selected("household"), await PageAsync(kit, "/items/new?area=nonsense", anna.Token));
    }

    [Fact]
    public async Task The_window_of_a_projects_step_offers_no_move_edit_area_or_person()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var project = await ItemAsync(kit, null, "Shed");
        var step = Guid.CreateVersion7();
        await kit.SqlAsync("update item set holds = 'project' where id = $1", project);
        await kit.SqlAsync("insert into item (id, owner_id, title, parent_id, position) values ($1, null, 'Paint', $2, 1)", step, project);
        var html = await PageAsync(kit, $"/items/{step}/window", anna.Token);
        foreach (var act in new[] { "/items/bulk/move", "/items/bulk/area", "/items/bulk/person", $"/items/{step}/edit" }) Assert.DoesNotContain(act, html);
        Assert.Contains("form=\"win-done\"", html);
        Assert.Contains("form=\"win-delete\"", html);
        Assert.DoesNotContain("&amp;pick=", html);                          // no choice of its own: only the way to its page
        Assert.Contains($"<a class=\"ts-fact\" href=\"/items/{step}?from=", html);
    }
}
