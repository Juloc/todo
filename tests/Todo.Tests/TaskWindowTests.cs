using System.Net;

namespace Todo.Tests;

/// <summary>The one window of a task, new and changed, through its page: each kind, each fact, refusals that keep what was typed, the steps, old addresses and the words of a new title.</summary>
public class TaskWindowTests
{
    /// <summary>A new task as the window posts it: the fields at their start unless said otherwise.</summary>
    internal static Task<HttpResponseMessage> NewAsync(AppKit kit, string token, params (string Name, string Value)[] fields)
    {
        (string Name, string Value)[] start = [("who", "mine"), ("who0", "mine"), ("repeat", "once"), ("priority", "2")];
        return kit.PostAsync("/items/new?from=%2F", token, [.. start.Where(s => fields.All(f => f.Name != s.Name)), .. fields]);
    }

    /// <summary>A save of the window of an item, with the version it holds unless one is given.</summary>
    internal static async Task<HttpResponseMessage> SaveAsync(AppKit kit, string token, Guid id, params (string Name, string Value)[] fields)
    {
        (string Name, string Value)[] version = fields.Any(f => f.Name == "version") ? [] : [("version", (await kit.SqlAsync("select version from item where id = $1", id))?.ToString() ?? "1")];
        return await kit.PostAsync($"/items/{id}/window?from=%2F", token, [.. fields, .. version]);
    }

    private static async Task<AppKit> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        kit.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        return kit;
    }

    private static Task<AppKit> ReadingMembersAsync() =>
        AppKit.StartAsync(background: false, options: o => o with { Roles = [o.Roles[0], new("member", new Base.Core.Localized("Member", "Mitglied"), ["items.read"])] });

    private static async Task<string> PageAsync(AppKit kit, string path, string token)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<object?> Column(AppKit kit, string column, string title) => await kit.SqlAsync($"select {column} from item where title = $1", title);

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date)", id, owner, title);
        return id;
    }

    private static string Day(int from) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(from).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Each_kind_is_made_with_its_facts_and_its_steps()
    {
        await using var kit = await StartAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var label = Guid.CreateVersion7();
        await kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, null, 'call', 1)", label);

        var made = await NewAsync(kit, token, ("title", "Plain"), ("kind", "task"), ("due", Day(3)), ("time", "09:15"), ("star", "0"), ("flip", "1"), ("note", "a note"), ("labels", label.ToString()),
            ("minutes", "30"), ("min_part", "10"), ("splittable", "1"), ("not_before", Day(1)), ("no_reminder", "1"), ("who", "household"));
        Assert.Equal(HttpStatusCode.SeeOther, made.StatusCode);
        Assert.StartsWith("/?added=", made.Headers.Location!.OriginalString);
        Assert.Equal(1L, await kit.SqlAsync($"select count(*) from item where title = 'Plain' and due_on = '{Day(3)}' and due_time = '09:15' and priority = 1 and note = 'a note' and minutes = 30 and min_part_minutes = 10 and splittable and not_before = '{Day(1)}' and no_reminder and owner_id is null"));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item_label l join item i on i.id = l.item_id where i.title = 'Plain'"));

        Assert.Equal(HttpStatusCode.SeeOther, (await NewAsync(kit, token, ("title", "Pack"), ("kind", "list"), ("s0", "Socks"), ("s1", "  "), ("s2", "Shirt"))).StatusCode);
        Assert.Equal("checklist|2", await kit.SqlAsync("select holds || '|' || (select count(*) from item k where k.parent_id = i.id) from item i where title = 'Pack'"));
        Assert.Equal(HttpStatusCode.SeeOther, (await NewAsync(kit, token, ("title", "Shed"), ("kind", "project"), ("s0", "First"), ("s1", "Second"), ("s2", "Third"))).StatusCode);
        Assert.Equal("First,Second,Third", await kit.SqlAsync("select string_agg(k.title, ',' order by k.position) from item k join item p on p.id = k.parent_id where p.title = 'Shed' and p.holds = 'project'"));
        // a task with a step typed behind its quiet line is a checklist
        Assert.Equal(HttpStatusCode.SeeOther, (await NewAsync(kit, token, ("title", "Errand"), ("kind", "task"), ("t0", "Stamp"))).StatusCode);
        Assert.Equal("checklist", await Column(kit, "holds", "Errand"));
        Assert.Equal(anna, await Column(kit, "owner_id", "Errand"));
    }

    [Theory]
    [InlineData("1-week", "every|1|week|0")]
    [InlineData("12-month", "every|12|month|0")]
    public async Task A_rhythm_is_one_choice(string repeat, string want)
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        Assert.Equal(HttpStatusCode.SeeOther, (await NewAsync(kit, token, ("title", "Mow"), ("repeat", repeat))).StatusCode);
        Assert.Equal(want, await kit.SqlAsync("select rule_kind || '|' || rule_n || '|' || rule_unit || '|' || rule_days from item where title = 'Mow'"));
    }

    [Fact]
    public async Task An_own_rhythm_takes_weekdays_or_counts_from_the_last_time_and_a_save_as_it_is_keeps_its_first_day()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        await NewAsync(kit, token, ("title", "Bins"), ("repeat", "own"), ("n", "3"), ("unit", "week"), ("wd", "1"), ("wd", "4"));
        Assert.Equal("weekdays 3 9", await kit.SqlAsync("select rule_kind || ' ' || rule_n || ' ' || rule_days from item where title = 'Bins'"));
        await NewAsync(kit, token, ("title", "Bath"), ("repeat", "own"), ("n", "7"), ("unit", "day"), ("from", "after"));
        await NewAsync(kit, token, ("title", "Tax"), ("repeat", "own"), ("n", "2"), ("unit", "year"));
        Assert.Equal("every 24 month", await kit.SqlAsync("select concat_ws(' ', rule_kind, rule_n, rule_unit) from item where title = 'Tax'"));
        Assert.Equal("after", await Column(kit, "rule_kind", "Bath"));

        var id = (Guid)(await Column(kit, "id", "Bath"))!;
        await kit.SqlAsync("update item set starts_on = current_date - 100 where id = $1", id);
        var shown = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-100).ToString("yyyy-MM-dd");
        var saved = await SaveAsync(kit, token, id, ("title", "Bath"), ("repeat", "own"), ("n", "7"), ("unit", "day"), ("from", "after"), ("due", shown), ("was", shown), ("who", "mine"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal(shown, await kit.SqlAsync("select starts_on::text from item where id = $1", id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SaveAsync(kit, token, id, ("title", "Bath"), ("repeat", "own"), ("n", "0"), ("unit", "week"), ("who", "mine"))).StatusCode);
    }

    [Theory]
    [InlineData("Bins tomorrow 18:00", null, "", 1, "18:00:00")]
    [InlineData("Bins tomorrow 18:00", 4, "", 4, "18:00:00")]          // a day chosen by hand wins
    [InlineData("Bins tomorrow 18:00", null, "07:30", 1, "07:30:00")]      // a time too
    public async Task The_words_of_a_new_title_are_read_and_what_was_chosen_wins(string text, int? day, string time, int wantDay, string wantTime)
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        await NewAsync(kit, token, ("title", text), ("due", day is { } d ? Day(d) : ""), ("time", time));
        Assert.Equal("Bins", await kit.SqlAsync("select title from item"));
        Assert.Equal(Day(wantDay), await kit.SqlAsync("select due_on::text from item"));
        Assert.Equal(wantTime, await kit.SqlAsync("select due_time::text from item"));
    }

    [Fact]
    public async Task A_new_title_names_area_person_and_rhythm_and_a_column_fills_only_what_the_words_leave_out()
    {
        await using var kit = await StartAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, _) = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        var own = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Own')", own, anna);
        await NewAsync(kit, token, ("title", "Rake #Garden +ben every week"));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where title = 'Rake' and area_id = $1 and assignee_id = $2 and owner_id is null and rule_kind = 'every'", area, ben));
        await NewAsync(kit, token, ("title", "Mow"), ("who", ben.ToString()), ("who0", ben.ToString()), ("area", area.ToString()), ("area0", area.ToString()), ("due", "2026-12-30"), ("day0", "2026-12-30"));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where title = 'Mow' and assignee_id = $1 and area_id = $2 and due_on = '2026-12-30' and owner_id is null", ben, area));
        await NewAsync(kit, token, ("title", "Weed 2026-12-31"), ("due", "2026-12-30"), ("day0", "2026-12-30"));
        Assert.Equal("2026-12-31", await kit.SqlAsync("select due_on::text from item where title = 'Weed'"));
        // the household's column: a private area named in the words stays in the title
        await NewAsync(kit, token, ("title", "Ours #Own"), ("who", "household"), ("who0", "household"));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where title = 'Ours #Own' and owner_id is null and assignee_id is null and area_id is null"));
    }

    [Fact]
    public async Task Several_lines_in_the_title_show_the_preview_first()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var answer = await NewAsync(kit, token, ("title", "One\nTwo tomorrow"));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains("action=\"/capture\"", await answer.Content.ReadAsStringAsync());
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item"));
    }

    [Fact]
    public async Task A_refused_save_names_its_field_and_keeps_what_was_typed()
    {
        await using var kit = await StartAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var secret = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Secretroom')", secret, anna);
        var refused = await NewAsync(kit, token, ("title", ""), ("kind", "list"), ("s0", "kept step"), ("note", "kept note"), ("minutes", "999"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var html = await refused.Content.ReadAsStringAsync();
        foreach (var kept in new[] { "kept step", "kept note", "999", "field-error" }) Assert.Contains(kept, html);
        // a household task takes a household area, a project does not repeat
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await NewAsync(kit, token, ("title", "x"), ("who", "household"), ("area", secret.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await NewAsync(kit, token, ("title", "x"), ("kind", "project"), ("repeat", "1-week"))).StatusCode);
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item"));

        var id = await ItemAsync(kit, null, "Bins");
        var stale = await kit.PostAsync($"/items/{id}/window?from=%2F", token, ("title", "Typed words"), ("who", "household"), ("repeat", "once"), ("version", "99"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);      // the window again, with a notice
        Assert.Contains("Typed words", await stale.Content.ReadAsStringAsync());
        Assert.Equal("Bins", await kit.SqlAsync("select title from item where id = $1", id));
    }

    [Fact]
    public async Task A_new_area_and_label_are_made_with_the_task_and_only_with_the_right()
    {
        await using var kit = await AppKit.StartAsync(background: false, options: o => o with { Roles = [o.Roles[0], new("member", new Base.Core.Localized("Member", "Mitglied"), ["items.read", "items.write"])] });
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, member) = await kit.AddPersonAsync("ben", "member");
        Assert.Equal(HttpStatusCode.SeeOther, (await NewAsync(kit, token, ("title", "Saw"), ("newarea", "Shed"), ("newlabel", "ladder"))).StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item i join area a on a.id = i.area_id join item_label l on l.item_id = i.id where i.title = 'Saw' and a.name = 'Shed'"));
        Assert.Equal(HttpStatusCode.Forbidden, (await NewAsync(kit, member, ("title", "Nail"), ("newarea", "Attic"))).StatusCode);
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from area where name = 'Attic'"));
    }

    [Fact]
    public async Task The_window_saves_every_fact_and_shows_a_stored_chore_as_a_task_with_its_rhythm()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, _) = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        var id = await ItemAsync(kit, null, "Old");
        Assert.Equal(HttpStatusCode.SeeOther, (await SaveAsync(kit, token, id, ("title", "New words"), ("note", "n"), ("flip", "1"), ("kind", "task"), ("due", Day(5)), ("time", "11:00"),
            ("repeat", "once"), ("who", ben.ToString()), ("area", area.ToString()), ("minutes", "20"), ("priority", "3"))).StatusCode);
        Assert.Equal(1L, await kit.SqlAsync($"select count(*) from item where title = 'New words' and note = 'n' and priority = 1 and due_on = '{Day(5)}' and due_time = '11:00' and assignee_id = '{ben}' and area_id = '{area}' and minutes = 20 and owner_id is null"));

        await kit.SqlAsync("update item set rule_kind = 'after', rule_n = 7, rule_unit = 'day', starts_on = current_date - 9, due_on = null where id = $1", id);
        var html = await PageAsync(kit, $"/items/{id}/window", token);
        Assert.DoesNotContain("Chore", html);
        Assert.Matches("value=\"own\"[^>]* checked", html);
        Assert.Matches("value=\"task\"[^>]* checked", html);
    }

    [Fact]
    public async Task The_keys_of_a_step_save_the_window_first_and_one_line_alone_has_no_keys()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        await NewAsync(kit, token, ("title", "Shed"), ("kind", "project"), ("s0", "First"), ("s1", "Second"));
        var id = (Guid)(await Column(kit, "id", "Shed"))!;
        var first = (Guid)(await Column(kit, "id", "First"))!;
        var second = (Guid)(await Column(kit, "id", "Second"))!;
        Task<HttpResponseMessage> Act(string act) => SaveAsync(kit, token, id, ("title", "Shed " + act[..2]), ("kind", "project"), ("repeat", "once"), ("who", "mine"), ("act", act));

        Assert.Equal(HttpStatusCode.OK, (await Act("step:" + first)).StatusCode);
        Assert.Equal("done", await kit.SqlAsync("select state from item where id = $1", first));
        Assert.Equal("Shed st", await kit.SqlAsync("select title from item where id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await Act("unstep:" + first)).StatusCode);
        Assert.Equal("open", await kit.SqlAsync("select state from item where id = $1", first));
        Assert.Equal(HttpStatusCode.OK, (await Act("up:" + second)).StatusCode);
        Assert.Equal("Second,First", await kit.SqlAsync("select string_agg(title, ',' order by position) from item where parent_id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await Act("drop:" + first)).StatusCode);
        var html = await PageAsync(kit, $"/items/{id}/window", token);
        Assert.DoesNotContain("value=\"drop:", html);
        Assert.Contains("value=\"step:", html);
        Assert.Equal(HttpStatusCode.NotFound, (await Act("drop:" + Guid.CreateVersion7())).StatusCode);
    }

    [Fact]
    public async Task A_done_task_opens_again_and_a_reader_and_another_person_have_no_way_to_change()
    {
        await using var kit = await ReadingMembersAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, reader) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, null, "Bins");
        var cid = Guid.CreateVersion7();
        await kit.PostAsync($"/items/{id}/done", token, ("cid", cid.ToString()), ("next", "/"));
        Assert.Contains($"/completions/{cid}/remove", await PageAsync(kit, $"/items/{id}/window", token));
        var read = await PageAsync(kit, $"/items/{id}/window", reader);
        foreach (var no in new[] { "task-form", "win-done", "win-delete", "name=\"act\"" }) Assert.DoesNotContain(no, read);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync($"/items/{id}/window", reader, ("title", "x"))).StatusCode);

        var own = await ItemAsync(kit, anna, "Private");
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{own}/window", reader))).StatusCode);
    }

    [Fact]
    public async Task Old_addresses_lead_into_the_one_window_and_the_history_is_its_own()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, null, "Bins");
        async Task<string> To(string path) => (await kit.Client.SendAsync(kit.Get(path, token))).Headers.Location!.OriginalString;
        Assert.Equal($"/items/{id}/window?from=%2Fitems", await To($"/items/{id}?from=%2Fitems"));      // the reminder's link too
        Assert.Equal($"/items/{id}/window?pick=all&from=%2Fitems", await To($"/items/{id}/edit?from=%2Fitems"));
        foreach (var pick in new[] { "day", "time", "repeat", "area", "person", "label", "all" })
            Assert.Contains("task-form", await PageAsync(kit, $"/items/{id}/window?pick={pick}", token));
        Assert.Contains("task-form", await PageAsync(kit, "/items/new?kind=chore", token));
        Assert.Contains($"/items/{id}/history", await PageAsync(kit, $"/items/{id}/window", token));
        Assert.Contains("Added", await PageAsync(kit, $"/items/{id}/history", token));
    }

    [Fact]
    public async Task A_search_is_titled_search_and_an_empty_list_says_one_line()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        Assert.Contains("Nothing on for today", await PageAsync(kit, "/", token));
        var found = await PageAsync(kit, "/?q=needle", token);
        Assert.Contains("<title>Search", found);
        Assert.Contains("Nothing found", found);
    }
}
