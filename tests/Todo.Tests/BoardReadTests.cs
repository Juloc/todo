using Base.Service;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Todo.Data;
using Todo.Services;

namespace Todo.Tests;

/// <summary><see cref="ReadBoard"/> against PostgreSQL: what the one list holds, and that another person's private item never comes, not through a stretch, a search or a filter.</summary>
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

    private static string Titles(BoardView v) => string.Join(",", v.Rows.Select(r => r.Item.Title).Order(StringComparer.Ordinal));

    [Fact]
    public void The_board_is_overdue_today_tomorrow_week_later_without_a_day_important_first_and_nothing_twice()
    {
        var today = new DateOnly(2026, 12, 29);
        BoardRow Row(string title, int? due, int priority = 2) =>
            new(new ItemRow(Guid.CreateVersion7(), title, true, null, null, null, null, null, null, "open", false, 0, null, null, Priority: priority), due is { } d ? today.AddDays(d) : null, 0, null, null, null);
        var rows = new[] { Row("none", null), Row("later", 3), Row("today b", 0), Row("old", -9), Row("today a important", 0, 1), Row("tomorrow", 1), Row("older", -20), Row("sunday", 5), Row("next monday", 6) };
        var s = Todo.Components.OneList.Split(rows, today);
        Assert.Equal(["old", "older"], s.Older.Select(r => r.Item.Title));
        Assert.Equal(["today a important", "today b"], s.Today.Select(r => r.Item.Title));
        Assert.Equal(["tomorrow"], s.Tomorrow.Select(r => r.Item.Title));
        Assert.Equal(["later", "sunday"], s.Week.Select(r => r.Item.Title));
        Assert.Equal(["next monday"], s.Later.Select(r => r.Item.Title));
        Assert.Equal(["none"], s.NoDay.Select(r => r.Item.Title));
        Assert.Equal(rows.Length, s.Older.Length + s.Today.Length + s.Tomorrow.Length + s.Week.Length + s.Later.Length + s.NoDay.Length);
    }

    [Fact]
    public async Task The_old_addresses_lead_into_the_one_list_and_keep_what_they_asked()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        foreach (var (old, to) in new[] { ("/inbox", "/areas?t=none"), ("/upcoming", "/#later"), ("/items", "/"), ("/items?q=mop", "/?q=mop"), ("/settings/areas", "/areas") })
        {
            var response = await kit.Client.SendAsync(kit.Get(old, token));
            Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
            Assert.Equal(to, response.Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public async Task The_star_toggles_the_priority_and_a_stranger_cannot()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        var mine = await ItemAsync(kit, "mine", anna, due: 0);
        async Task<string> Priority() => (await kit.SqlAsync("select priority::text from item where id = $1", mine))!.ToString()!;
        Assert.False((await RunAsync<SetImportant, ImportantInput, None>(kit, ben, new(mine, true))).Ok);
        Assert.False((await RunAsync<SetArchived, ArchiveInput, None>(kit, ben, new(mine, true))).Ok);
        Assert.Equal("2", await Priority());
        Assert.True((await RunAsync<SetImportant, ImportantInput, None>(kit, token, new(mine, true))).Ok);
        Assert.Equal("1", await Priority());
        Assert.True((await RunAsync<SetImportant, ImportantInput, None>(kit, token, new(mine, false))).Ok);
        Assert.Equal("2", await Priority());
    }

    [Fact]
    public async Task An_area_keeps_its_colour_unless_told_and_only_its_people_change_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        var id = (await RunAsync<SaveArea, AreaInput, Guid>(kit, token, new(null, "Garden", "sun", false, 4))).Value;
        Assert.True((await RunAsync<SaveArea, AreaInput, Guid>(kit, token, new(id, "Garden", "car", false))).Ok);
        async Task<string> Look() => (await kit.SqlAsync("select icon || ' ' || coalesce(color::text, '-') from area where id = $1", id))!.ToString()!;
        Assert.Equal("car 4", await Look());
        Assert.False((await RunAsync<SaveAreaLooks, AreaLooksInput, None>(kit, ben, new([new(id, "home", 1)]))).Ok);
        Assert.False((await RunAsync<SaveAreaLooks, AreaLooksInput, None>(kit, token, new([new(id, "nope", 1)]))).Ok);
        Assert.True((await RunAsync<SaveAreaLooks, AreaLooksInput, None>(kit, token, new([new(id, "home", null)]))).Ok);
        Assert.Equal("home -", await Look());
    }

    [Fact]
    public async Task A_resting_areas_tasks_stand_in_no_list_and_no_number_but_search_and_the_area_show_them()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, resting) values ($1, null, 'Games', true)", area);
        await ItemAsync(kit, "awake", due: 0);
        await ItemAsync(kit, "asleep today", due: 0, area: area);
        await ItemAsync(kit, "asleep old", due: -400, area: area);
        await ItemAsync(kit, "asleep undated", area: area);
        var chore = await ItemAsync(kit, "asleep chore", area: area);
        await kit.SqlAsync("update item set rule_kind = 'every', rule_n = 1, rule_unit = 'day', starts_on = current_date where id = $1", chore);
        var before = await kit.SqlAsync("select string_agg(version::text || updated_at::text, ',' order by id) from item");

        var list = await ReadAsync(kit, token, new BoardQuery());
        Assert.Equal("awake", Titles(list));
        Assert.Equal(1, list.Counts.Today);
        var today = await RunAsync<ReadToday, TodayQuery, TodayView>(kit, token, new TodayQuery(null));
        Assert.Equal(["awake"], today.Value.Rows.Select(r => r.Item.Title));
        Assert.Contains("asleep old", Titles(await ReadAsync(kit, token, new BoardQuery(Words: "asleep"))));
        Assert.Equal("asleep chore,asleep old,asleep today,asleep undated,awake", Titles(await ReadAsync(kit, token, new BoardQuery(Opened: [area]))));
        Assert.Equal("asleep chore,asleep old,asleep today,asleep undated", Titles(await ReadAsync(kit, token, new BoardQuery(Resting: true))));
        Assert.Equal("asleep old", Titles(await ReadAsync(kit, token, new BoardQuery(Words: "old", Resting: true))));
        Assert.Empty((await ReadAsync(kit, token, new BoardQuery(Words: "awake", Resting: true))).Rows);
        Assert.Contains("asleep old", await (await kit.Client.SendAsync(kit.Get("/?area=" + area, token))).Content.ReadAsStringAsync());
        Assert.Equal(before, await kit.SqlAsync("select string_agg(version::text || updated_at::text, ',' order by id) from item"));
    }

    [Fact]
    public void The_proposal_of_the_ai_is_checked_and_what_is_not_allowed_is_dropped()
    {
        AreaRow[] areas = [new(Guid.CreateVersion7(), "Car", "home", true, 0), new(Guid.CreateVersion7(), "Garden", "home", true, 0, 3)];
        var looks = Todo.Ai.ProposeLooks.Read("""{"areas":[{"n":1,"icon":"car","color":12},{"n":2,"icon":"<script>","color":5},{"n":7,"icon":"sun","color":1}]}""", areas);
        Assert.Equal([new AreaLook(areas[0].Id, "car", null), new AreaLook(areas[1].Id, "home", 5)], looks);
        Assert.Empty(Todo.Ai.ProposeLooks.Read("Here you are!", areas));
    }

    private static async Task<Base.Core.Result<TOut>> RunAsync<TService, TIn, TOut>(AppKit kit, string token, TIn input) where TService : Service<TIn, TOut>
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        return await rs.Run(scope.ServiceProvider.GetRequiredService<TService>(), input, default);
    }

    [Fact]
    public async Task Areas_come_in_their_own_order_then_by_name()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        foreach (var (name, owner, sort) in new (string, Guid?, int)[] { ("b own", anna, 0), ("c", null, 0), ("a late", null, 2), ("z early", anna, 1) })
            await kit.SqlAsync("insert into area (id, owner_id, name, sort) values ($1, $2, $3, $4)", Guid.CreateVersion7(), owner, name, sort);
        string[] wanted = ["b own", "c", "z early", "a late"];
        Assert.Equal(wanted, (await ReadAsync(kit, token, new BoardQuery())).Areas.Select(a => a.Name));

        await using var scope = kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        var listed = await rs.Run(scope.ServiceProvider.GetRequiredService<ListAreas>(), new None(), default);
        Assert.Equal(wanted, listed.Value.Select(a => a.Name));
    }

    [Fact]
    public async Task Another_persons_private_item_never_comes_not_in_any_stretch()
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

        await ItemAsync(kit, "secret old", anna, due: -5);
        await ItemAsync(kit, "secret later", anna, due: 9);
        await ItemAsync(kit, "secret undated", anna);
        foreach (var q in new BoardQuery[] { new(), new(Words: "secret"), new(Labels: [label]), new(Opened: [area]), new(Resting: true) })
        {
            var view = await ReadAsync(kit, ben, q);
            Assert.Empty(view.Rows);
            Assert.DoesNotContain(view.RowLabels, l => l.ItemId == secret);
            Assert.DoesNotContain(view.Areas, a => a.Id == area);
        }
        foreach (var path in new[] { "/", "/?more=older&more=later&more=noday", "/?area=" + area, "/areas", "/areas?t=" + area, "/areas?t=none", "/areas?show=rest", "/?show=rest" })
            Assert.DoesNotContain("secret", await (await kit.Client.SendAsync(kit.Get(path, ben))).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task What_rests_is_found_with_the_filter_and_a_press_wakes_the_area()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        async Task<HttpResponseMessage> Get(string path) => await kit.Client.SendAsync(kit.Get(path, token));
        async Task<string> Html(string path) => await (await Get(path)).Content.ReadAsStringAsync();
        await ItemAsync(kit, "awake", due: 0);
        // without a resting area the filter does not name it, and its address leads to what is open
        Assert.DoesNotContain("show=rest", await Html("/"));
        Assert.Equal("/areas", (await Get("/areas?show=rest")).Headers.Location?.OriginalString);
        var (games, empty) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await kit.SqlAsync("insert into area (id, owner_id, name, resting) values ($1, null, 'Games', true), ($2, null, 'Skiing', true)", games, empty);
        await ItemAsync(kit, "asleep", area: games);

        Assert.DoesNotContain("asleep", await Html("/areas"));
        var html = await Html("/areas?show=rest");
        Assert.Contains("asleep", html);
        Assert.DoesNotContain("awake", html);
        Assert.Contains($"action=\"/areas/{games:D}/wake\"", html);
        Assert.Contains($"action=\"/areas/{empty:D}/wake\"", html);          // one without tasks can be woken too
        Assert.Contains("asleep", await Html("/?show=rest"));
        // "Offen" does not show a resting area: its bare address leads to what is open, the old place of the resting ones to them
        Assert.Equal("/areas", (await Get("/areas?t=" + games)).Headers.Location?.OriginalString);
        Assert.Equal("/areas?show=rest", (await Get("/areas?t=rest")).Headers.Location?.OriginalString);

        var woken = await kit.PostAsync($"/areas/{games:D}/wake", token);
        Assert.StartsWith("/areas?t=" + games, woken.Headers.Location?.OriginalString);
        Assert.Contains("asleep", await Html("/areas"));
        Assert.DoesNotContain("asleep", await Html("/areas?show=rest"));
    }

    [Fact]
    public async Task Another_status_leads_out_of_a_tab_it_does_not_show()
    {
        await using var kit = await AppKit.StartAsync();
        var anna = await kit.AddPersonAsync("anna", "admin");
        Guid awake = Guid.CreateVersion7(), asleep = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon, resting, sort) values ($1, null, 'Kitchen', 'home', false, 0), ($2, null, 'Old game', 'home', true, 1)", awake, asleep);

        async Task<string> At(Guid area, string status)
        {
            var answer = await kit.Client.SendAsync(kit.Get($"/areas?t={area:D}{status}", anna.Token));
            return (int)answer.StatusCode == 200 ? "stays" : answer.Headers.Location!.OriginalString;
        }

        // "Offen" after a resting area was open, with the filter's empty value and with the filter taken off
        Assert.Equal("/areas", await At(asleep, "&show="));
        Assert.Equal("/areas", await At(asleep, ""));
        Assert.Equal("/areas?show=rest&important=1", await At(awake, "&show=rest&important=1"));
        foreach (var (area, status) in new[] { (asleep, "&show=rest"), (awake, ""), (awake, "&show=done"), (asleep, "&show=done") }) Assert.Equal("stays", await At(area, status));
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

        var found = await ReadAsync(kit, token, new BoardQuery(Words: "needle"));
        Assert.Equal("area needle,chore needle,undated needle", Titles(found));
        Assert.False(found.Capped);
        Assert.Equal(1, found.Counts.Today);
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
        Assert.Equal("later step,now step", Titles(await ReadAsync(kit, token, new BoardQuery(Labels: [label]))));
        Assert.Empty((await ReadAsync(kit, token, new BoardQuery(Labels: [other]))).Rows);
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
        foreach (var path in new[] { "/", "/persons", "/?q=errand", $"/?person={anna.Id}" })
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
        Assert.Contains($"/completions/{cid}/remove", await PageAsync(kit, "/?show=done", anna.Token));
        await kit.PostAsync($"/completions/{cid}/remove", anna.Token, ("next", "/"));
        Assert.DoesNotContain($"/completions/{cid}/remove", await PageAsync(kit, "/?show=done", anna.Token));

        var version = (int)(await kit.SqlAsync("select version from item where id = $1", item))!;
        await kit.PostAsync($"/items/{item}/delete", anna.Token, ("version", version.ToString()), ("next", "/"));
        Assert.DoesNotContain("Water the plants", await PageAsync(kit, "/", anna.Token));
        await kit.PostAsync($"/items/restore?id={item}&next=%2F", anna.Token);
        Assert.Contains("Water the plants", await PageAsync(kit, "/", anna.Token));
    }

    [Fact]
    public async Task The_form_preselects_only_what_the_person_may_see()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        var secret = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Geheimraum')", secret, ben.Id);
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
