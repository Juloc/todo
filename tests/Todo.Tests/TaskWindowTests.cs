using System.Net;

namespace Todo.Tests;

/// <summary>The task window through its page: the acts, the words that save themselves, the steps, the facts.</summary>
public class TaskWindowTests
{
    private static async Task<string> PageAsync(AppKit kit, string path, string token)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title, int? due = 0)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date + $4::int)", id, owner, title, due);
        return id;
    }

    private static async Task<AppKit> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        kit.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        return kit;
    }

    [Fact]
    public async Task The_window_has_its_keys_above_its_words_as_fields_and_the_history_at_its_end()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, null, "Water the plants", due: -3);
        var html = await PageAsync(kit, $"/items/{id}/window?from=%2Fitems", token);
        Assert.Contains("like-sheet", html);
        Assert.Contains("form=\"win-done\"", html);
        Assert.Contains("form=\"win-delete\"", html);
        Assert.Contains("class=\"ts-title\"", html);
        Assert.Contains("class=\"ts-note\"", html);
        Assert.Contains("Add a step", html);
        Assert.Contains("late-text", html);
        Assert.Contains("All details", html);
        Assert.DoesNotContain("sheet-foot", html);
        Assert.DoesNotContain("days late", html);
        Assert.Contains("&amp;pick=all", html);                               // "All details": the complete form over the window
        Assert.Contains("History and more", html);
        Assert.Contains("Added", html);
        foreach (var no in new[] { "Move</", "&amp;pick=day\" data-dialog=\"\" class=\"btn" }) Assert.DoesNotContain(no, html);
        var old = await kit.Client.SendAsync(kit.Get($"/items/{id}?from=%2Fitems", token));
        Assert.Equal($"/items/{id}/window?from=%2Fitems", old.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Title_and_note_save_themselves_and_the_first_step_keeps_the_cursor()
    {
        await using var kit = await StartAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, anna, "Plain");
        var window = $"/items/{id}/window?from=%2Fitems";

        var saved = await kit.PostAsync(window, token, ("do", "title"), ("value", "Renamed"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal(window, saved.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync(window, token, ("do", "note"), ("value", "Two\r\nlines"))).StatusCode);
        Assert.Equal("Renamed|Two\nlines", await kit.SqlAsync("select title || '|' || replace(note, chr(13), '') from item where id = $1", id));
        var refused = await kit.PostAsync(window, token, ("do", "title"), ("value", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("notice", await refused.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync(window, ben, ("do", "title"), ("value", "Mine"))).StatusCode);

        var added = await kit.PostAsync(window, token, ("do", "add"), ("title", "First"));
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var html = await added.Content.ReadAsStringAsync();
        Assert.Contains("First", html);
        Assert.Contains("autofocus", html);
        Assert.Equal("checklist", await kit.SqlAsync("select holds from item where id = $1", id));
        Assert.DoesNotContain("autofocus", await PageAsync(kit, window, token));

        // the delete works after the changes above raised the version, and offers Undo
        var gone = await kit.PostAsync("/items/bulk", token, ("do", "delete"), ("id", id.ToString()), ("next", "/items"));
        Assert.Equal(HttpStatusCode.SeeOther, gone.StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is not null", id));
    }

    /// <summary>The keys of a late task do what they say: the test sends exactly the form the window holds, so a key that leads to the wrong address turns red.</summary>
    [Theory]
    [InlineData("win-today", 0)]
    public async Task A_late_task_goes_to_the_day_its_key_names(string key, int days)
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, null, "Old", due: -40);
        var html = await PageAsync(kit, $"/items/{id}/window?from=%2F", token);
        var form = System.Text.RegularExpressions.Regex.Match(html, "<form[^>]*id=\"?" + key + "[\" >].*?</form>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        var action = System.Text.RegularExpressions.Regex.Match(form, "action=\"?([^\" >]+)").Groups[1].Value;
        var fields = System.Text.RegularExpressions.Regex.Matches(form, "name=\"?([a-z]+)\"? value=\"?([^\" >]*)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToArray();
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync(action, token, fields)).StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and due_on between current_date + $2 - 1 and current_date + $2 + 1", id, days));
    }

    [Fact]
    public async Task A_done_task_shows_plain_words_and_opens_again_and_a_reader_has_no_keys()
    {
        await using var kit = await AppKit.StartAsync(background: false, options: o => o with { Roles = [o.Roles[0], new("member", new Base.Core.Localized("Member", "Mitglied"), ["items.read"])] });
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, reader) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, null, "Bins");
        var cid = Guid.CreateVersion7();
        await kit.PostAsync($"/items/{id}/done", token, ("cid", cid.ToString()), ("next", "/"));
        var done = await PageAsync(kit, $"/items/{id}/window", token);
        Assert.Contains($"/completions/{cid}/remove", done);
        Assert.DoesNotContain("class=\"ts-title\"", done);
        var read = await PageAsync(kit, $"/items/{id}/window", reader);
        foreach (var no in new[] { "form=\"win-done\"", "form=\"win-delete\"", "class=\"ts-title\"", "ts-new", "&amp;pick=", "/edit?from=" }) Assert.DoesNotContain(no, read);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync($"/items/{id}/window", reader, ("do", "title"), ("value", "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync($"/items/{id}/window?pick=day", reader, ("do", "set"), ("value", ""))).StatusCode);
    }

    private static Task<HttpResponseMessage> SetAsync(AppKit kit, string token, Guid id, string pick, string value) =>
        kit.PostAsync($"/items/{id}/window?from=%2Fitems&pick={pick}", token, ("do", "set"), ("value", value));

    private static async Task<object?> ColumnAsync(AppKit kit, Guid id, string column) => await kit.SqlAsync($"select {column} from item where id = $1", id);

    private static string Day(int from) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(from).ToString("yyyy-MM-dd");

    [Fact]
    public async Task Each_choice_shows_its_card_and_one_press_changes_the_fact()
    {
        await using var kit = await StartAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, _) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, null, "Shared chore of all");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        var own = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Secretroom')", own, anna);
        var label = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        await kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, null, 'call', 1), ($2, null, 'quick', 2)", label, second);

        foreach (var pick in new[] { "day", "time", "repeat", "area", "person", "label" })
        {
            var card = await PageAsync(kit, $"/items/{id}/window?from=%2Fitems&pick={pick}", token);
            Assert.Contains(pick is "area" or "label" ? "<b-picker" : "id=\"win-pick\"", card);
            Assert.DoesNotContain("class=\"ts-title\"", card);
        }
        var areas = await PageAsync(kit, $"/items/{id}/window?pick=area", token);
        Assert.Contains("Garden", areas);
        Assert.DoesNotContain("Secretroom", areas);       // a household item takes a household area only

        var answer = await SetAsync(kit, token, id, "day", Day(1));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains("class=\"ts-title\"", await answer.Content.ReadAsStringAsync());      // the window again
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "day", Day(20))).StatusCode);
        Assert.Equal(20, await ColumnAsync(kit, id, "due_on - current_date"));
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "time", "09:00")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "time", "11:15")).StatusCode);
        // the clock holds the time, the calendar the day; the key "without" takes it away
        Assert.Contains("name=\"value\" type=\"time\" value=\"11:15\"", await PageAsync(kit, $"/items/{id}/window?pick=time", token));
        Assert.Matches("name=\"value\" type=\"date\"[^>]* value=\"" + Day(20), await PageAsync(kit, $"/items/{id}/window?pick=day", token));
        Assert.Equal(HttpStatusCode.OK, (await kit.PostAsync($"/items/{id}/window?from=%2Fitems&pick=time", token, ("do", "set"), ("value", "11:15"), ("none", "1"))).StatusCode);
        Assert.IsType<DBNull>(await ColumnAsync(kit, id, "due_time"));
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "area", area.ToString())).StatusCode);
        Assert.Equal(area, await ColumnAsync(kit, id, "area_id"));
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "person", ben.ToString())).StatusCode);
        Assert.Equal(ben, await ColumnAsync(kit, id, "assignee_id"));
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "person", "")).StatusCode);
        Assert.IsType<DBNull>(await ColumnAsync(kit, id, "assignee_id"));

        // "Fertig" sends the ticks as a whole
        await kit.PostAsync($"/items/{id}/window?pick=label", token, ("do", "set"), ("value", label.ToString()), ("value", second.ToString()));
        Assert.Equal(2L, await kit.SqlAsync("select count(*) from item_label where item_id = $1", id));
        await kit.PostAsync($"/items/{id}/window?pick=label", token, ("do", "set"));
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item_label where item_id = $1", id));

        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "repeat", "12-month")).StatusCode);
        Assert.Equal((short)12, await ColumnAsync(kit, id, "rule_n"));
        Assert.DoesNotContain("name=\"none\"", await PageAsync(kit, $"/items/{id}/window?pick=day", token));       // a repeating item has a day

        // forged values are refused and say so
        foreach (var (pick, value) in new[] { ("area", own.ToString()), ("area", "nonsense"), ("person", Guid.NewGuid().ToString()), ("label", Guid.NewGuid().ToString()), ("repeat", "0-day"), ("day", "soon") })
        {
            var refused = await SetAsync(kit, token, id, pick, value);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Contains("notice", await refused.Content.ReadAsStringAsync());
        }
        Assert.Equal(area, await ColumnAsync(kit, id, "area_id"));
    }

    [Fact]
    public async Task An_own_and_a_shared_item_are_changed_by_whom_may_and_another_persons_is_not_found()
    {
        await using var kit = await StartAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (ben, benToken) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, anna, "Errand");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Own')", area, anna);
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, token, id, "area", area.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/items/{id}/window?pick=person", benToken))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetAsync(kit, benToken, id, "day", Day(1))).StatusCode);

        await kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", id, ben);
        var window = await PageAsync(kit, $"/items/{id}/window", benToken);
        Assert.DoesNotContain("&amp;pick=area", window);       // only the owner files a private item
        Assert.Contains("&amp;pick=day", window);
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, benToken, id, "day", Day(2))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetAsync(kit, benToken, id, "area", "")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(kit, benToken, id, "person", ben.ToString())).StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and owner_id = $2 and area_id = $3 and assignee_id = $4", id, anna, area, ben));
    }

    [Fact]
    public async Task The_new_task_sheet_is_one_line_with_its_key_and_nothing_more()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var html = await PageAsync(kit, "/", token);
        Assert.Contains("e.g. bins out", html);
        var sheet = html[html.IndexOf("id=\"quick-form\"", StringComparison.Ordinal)..];
        sheet = sheet[..sheet.IndexOf("</form>", StringComparison.Ordinal)];
        Assert.DoesNotContain("mf-line", sheet);                                          // nothing beside the field: that place is the AI's, which is not connected here
        Assert.Matches(@"(?s)<button(?=[^>]*\bgo\b)(?=[^>]*\bwide\b)[^>]*>(?:(?!</button>).)*Create", sheet);     // the one big key at the foot
        foreach (var gone in new[] { "qa-icons", "mf-chips", "data-t-prio", "All fields" }) Assert.DoesNotContain(gone, html);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/items/new", token))).StatusCode);
    }

    [Fact]
    public async Task A_search_is_titled_search_and_an_empty_list_says_one_line()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var empty = await PageAsync(kit, "/", token);
        Assert.Contains("Nothing on for today", empty);
        var found = await PageAsync(kit, "/?q=needle", token);
        Assert.Contains("<title>Search", found);
        Assert.Contains("Nothing found", found);
    }

    [Fact]
    public async Task The_full_form_stands_in_the_window_and_saving_comes_back_to_it()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, null, "Bins");
        var all = $"/items/{id}/window?from=%2Fitems&pick=all";
        var form = await PageAsync(kit, all, token);
        Assert.Contains("id=\"item-form\"", form);
        Assert.Contains("value=\"Bins\"", form);
        var saved = await kit.PostAsync(all, token, ("title", "Bins out"), ("kind", "task"), ("version", "1"), ("who", "household"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Contains("class=\"ts-title\"", await saved.Content.ReadAsStringAsync());
        Assert.Equal("Bins out", await ColumnAsync(kit, id, "title"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await kit.PostAsync(all, token, ("title", ""), ("kind", "task"), ("version", "2"), ("who", "household"))).StatusCode);
    }

    [Fact]
    public async Task The_own_rhythm_a_new_area_and_the_star_are_each_one_post()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, null, "Mow");
        var repeat = $"/items/{id}/window?pick=repeat";
        Assert.Contains("id=\"win-own\"", await PageAsync(kit, repeat, token));
        Assert.Equal(HttpStatusCode.OK, (await kit.PostAsync(repeat, token, ("do", "set"), ("own", "1"), ("n", "3"), ("unit", "week"), ("wd", "1"), ("wd", "4"))).StatusCode);
        Assert.Equal("weekdays 3 9", await kit.SqlAsync("select rule_kind || ' ' || rule_n || ' ' || rule_days from item where id = $1", id));
        // the first of the chosen days from today, not three weeks on
        Assert.InRange(Convert.ToInt32(await ColumnAsync(kit, id, "starts_on - current_date")), -1, 4);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await kit.PostAsync(repeat, token, ("do", "set"), ("own", "1"), ("n", "0"), ("unit", "week"))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await kit.PostAsync($"/items/{id}/window?pick=area", token, ("do", "new"), ("name", "Shed"))).StatusCode);
        Assert.Equal("Shed", await kit.SqlAsync("select a.name from item i join area a on a.id = i.area_id where i.id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await kit.PostAsync($"/items/{id}/window?pick=label", token, ("do", "new"), ("name", "ladder"), ("ticks", "1"))).StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item_label where item_id = $1", id));

        Assert.Equal(HttpStatusCode.OK, (await kit.PostAsync($"/items/{id}/window", token, ("do", "star"), ("on", "1"))).StatusCode);
        Assert.Equal((short)1, await ColumnAsync(kit, id, "priority"));
    }
}
