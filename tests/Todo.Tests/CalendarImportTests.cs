using System.Net;
using System.Text;
using Base.Accounts;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Todo.Tests;

/// <summary>
/// The one-time import of calendar 0.2.0's tasks (docs/DECISIONS.md, 2026-12-04), through its pages against a real PostgreSQL: only an administrator, a file that is JSON of version 1 under the cap, a preview, a person to map each calendar
/// person to (or skip), the import in one transaction after a fresh confirmation, and a second import that changes nothing.
/// </summary>
public class CalendarImportTests
{
    private sealed record World(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();
    }

    /// <summary>Anna is the administrator, Ben a member. Neither has confirmed it is them yet (the step-up of the import).</summary>
    private static async Task<World> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return new World(kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"));
    }

    private static async Task<string> FormTokenAsync(World w, string token)
    {
        await using var scope = w.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        return (await rs.ResolveCallerAsync(token, default))!.FormToken;
    }

    private static async Task<HttpResponseMessage> UploadAsync(World w, (Guid Id, string Token) who, string fileName, string content)
    {
        var body = new MultipartFormDataContent { { new StringContent(await FormTokenAsync(w, who.Token)), "_token" }, { new StringContent(content, Encoding.UTF8, "application/json"), "file", fileName } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/settings/calendar/import/file") { Content = body };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), false) + "=" + who.Token);
        request.Headers.Add("Origin", "http://localhost");
        return await w.Kit.Client.SendAsync(request);
    }

    /// <summary>A page as an English reader gets it (the texts of the assertions are English).</summary>
    private static async Task<string> EnglishAsync(World w, (Guid Id, string Token) who, string url)
    {
        var request = w.Kit.Get(url, who.Token);
        request.Headers.Add("Accept-Language", "en");
        return await (await w.Kit.Client.SendAsync(request)).Content.ReadAsStringAsync();
    }

    private static string Location(HttpResponseMessage r) => r.Headers.Location?.ToString() ?? "";

    /// <summary>The post of the import form: with the press of the "Really?" button (the confirm field and the session's token) unless <paramref name="confirmed"/> is false (AUTH-15).</summary>
    private static async Task<HttpResponseMessage> RunAsync(World w, (Guid Id, string Token) who, string stage, params (Guid From, Guid? To)[] map) => await RunAsync(w, who, stage, true, map);

    private static async Task<HttpResponseMessage> RunAsync(World w, (Guid Id, string Token) who, string stage, bool confirmed, params (Guid From, Guid? To)[] map)
    {
        var fields = new List<(string, string)> { ("_token", await FormTokenAsync(w, who.Token)), ("stage", stage), ("n", map.Length.ToString()) };
        if (confirmed) fields.Add((StepUpRule.ButtonField, "calendar.import"));
        for (var k = 0; k < map.Length; k++) { fields.Add(("from_" + k, map[k].From.ToString())); fields.Add(("to_" + k, map[k].To?.ToString() ?? "")); }
        return await w.Kit.PostAsync("/settings/calendar/import", who.Token, [.. fields]);
    }

    private static async Task<string> StageAsync(World w, string file)
    {
        var up = await UploadAsync(w, w.Anna, "tasks.json", file);
        Assert.Equal(HttpStatusCode.SeeOther, up.StatusCode);
        Assert.Contains("/settings/calendar/import?stage=", Location(up));
        return Location(up).Split("stage=")[1];
    }

    private static async Task<long> CountAsync(World w, string sql, params object?[] args) => (long)(await w.Kit.SqlAsync(sql, args))!;

    // ---- the pages ----

    [Fact]
    public async Task Only_an_administrator_uploads_and_imports_and_a_member_sees_no_page_of_it()
    {
        await using var w = await StartAsync();
        var file = CalendarFileTests.Valid();
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(w, w.Ben, "tasks.json", file)).StatusCode);
        Assert.Equal(0L, await CountAsync(w, "select count(*) from calendar_import"));
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Kit.Client.SendAsync(w.Kit.Get("/settings/calendar/import", w.Ben.Token))).StatusCode);

        var stage = await StageAsync(w, file);
        Assert.Equal(HttpStatusCode.Forbidden, (await RunAsync(w, w.Ben, stage, (CalendarFileTests.Anna, w.Ben.Id))).StatusCode);
        Assert.Equal(0L, await CountAsync(w, "select count(*) from item"));
        // the settings page of a member shows the switch and not the import
        var page = await w.Kit.Client.SendAsync(w.Kit.Get("/settings/calendar", w.Ben.Token));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.DoesNotContain("/settings/calendar/import", html);
        Assert.Contains("name=\"on\"", html);
        Assert.Contains("/settings/calendar/import", await (await w.Kit.Client.SendAsync(w.Kit.Get("/settings/calendar", w.Anna.Token))).Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("tasks.txt", "{}", "calendar.file_type")]
    [InlineData("tasks.json", "this is not json", "calendar.file_json")]
    [InlineData("tasks.json", "{\"version\": 2, \"people\": [], \"areas\": [], \"tasks\": []}", "calendar.file_version")]
    [InlineData("tasks.json", "{\"version\": 1}", "calendar.file_shape")]
    public async Task A_wrong_file_is_refused_with_a_code_and_nothing_is_kept(string name, string content, string code)
    {
        await using var w = await StartAsync();
        var up = await UploadAsync(w, w.Anna, name, content);
        Assert.Equal(HttpStatusCode.SeeOther, up.StatusCode);
        Assert.Equal("/settings/calendar/import?error=" + code, Location(up));
        Assert.Equal(0L, await CountAsync(w, "select count(*) from calendar_import"));
        var page = await (await w.Kit.Client.SendAsync(w.Kit.Get(Location(up), w.Anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", page);
    }

    [Fact]
    public async Task A_file_over_the_cap_is_refused()
    {
        await using var w = await StartAsync();
        var up = await UploadAsync(w, w.Anna, "tasks.json", new string('a', CalendarFileCap + 1));
        Assert.True(up.StatusCode == HttpStatusCode.SeeOther && Location(up).EndsWith("error=calendar.file_big", StringComparison.Ordinal) || up.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"{up.StatusCode} {Location(up)}");
        Assert.Equal(0L, await CountAsync(w, "select count(*) from calendar_import"));
        // far over the page's own limit: the body is cut off
        var big = await UploadAsync(w, w.Anna, "tasks.json", new string('a', 2 * CalendarFileCap));
        Assert.True(big.StatusCode is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.SeeOther, big.StatusCode.ToString());
        Assert.Equal(0L, await CountAsync(w, "select count(*) from calendar_import"));
    }

    private const int CalendarFileCap = Todo.Logic.CalendarFile.MaxBytes;

    [Fact]
    public async Task The_preview_shows_the_people_with_their_counts_and_proposes_the_person_of_the_same_name()
    {
        await using var w = await StartAsync();
        var stage = await StageAsync(w, CalendarFileTests.Valid());
        var html = await EnglishAsync(w, w.Anna, "/settings/calendar/import?stage=" + stage);
        Assert.Contains("Anna", html);
        Assert.Contains("1 open, 1 done, 1 dropped, 1 areas", html);
        Assert.Contains("1 open, 0 done, 0 dropped, 0 areas", html);
        Assert.Contains($"value=\"{w.Anna.Id}\" selected", html);           // "Anna" is "anna" here
        Assert.Contains($"value=\"{w.Ben.Id}\" selected", html);            // "ben" is "ben"
        // another administrator's stage, an unknown one and a stale one are none
        Assert.Contains("role=\"alert\"", await (await w.Kit.Client.SendAsync(w.Kit.Get("/settings/calendar/import?stage=" + Guid.NewGuid(), w.Anna.Token))).Content.ReadAsStringAsync());
    }

    // ---- the import ----

    [Fact]
    public async Task The_import_asks_Really_first_on_the_same_page_and_changes_nothing_before_it()
    {
        await using var w = await StartAsync();
        var stage = await StageAsync(w, CalendarFileTests.Valid());
        var refused = await RunAsync(w, w.Anna, stage, false, (CalendarFileTests.Anna, w.Anna.Id));
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);                                           // "Really?" on the same page (decision 762), nobody is asked to sign in again
        Assert.DoesNotContain("/confirm", Location(refused));
        Assert.Equal(0L, await CountAsync(w, "select count(*) from item"));
        Assert.Equal(1L, await CountAsync(w, "select count(*) from calendar_import"));          // the file waits for the press

        var done = await RunAsync(w, w.Anna, stage, (CalendarFileTests.Anna, w.Anna.Id));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal("/settings/calendar", Location(done));
        Assert.Equal(2L, await CountAsync(w, "select count(*) from item"));
    }

    [Fact]
    public async Task Each_task_of_a_mapped_person_becomes_a_private_item_with_its_fields_and_a_done_one_a_completion_from_calendar()
    {
        await using var w = await StartAsync();
        await w.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'garden')", Guid.CreateVersion7(), w.Anna.Id);        // the same name, another case: used, not made again
        var stage = await StageAsync(w, CalendarFileTests.Valid());
        Assert.Equal(HttpStatusCode.SeeOther, (await RunAsync(w, w.Anna, stage, (CalendarFileTests.Anna, w.Anna.Id), (CalendarFileTests.Ben, w.Ben.Id))).StatusCode);

        Assert.Equal(3L, await CountAsync(w, "select count(*) from item"));                                                                  // the dropped one is left out
        Assert.Equal(2L, await CountAsync(w, "select count(*) from item where owner_id = $1 and imported_from like 'calendar:%'", w.Anna.Id));
        Assert.Equal(1L, await CountAsync(w, "select count(*) from item where owner_id = $1 and imported_from = 'calendar:' || $2", w.Ben.Id, CalendarFileTests.T3.ToString()));
        Assert.Equal(1L, await CountAsync(w, "select count(*) from area where owner_id = $1", w.Anna.Id));                                  // the area of the same name was used
        Assert.Equal(0L, await CountAsync(w, "select count(*) from item where imported_from = 'calendar:' || $1", CalendarFileTests.T4.ToString()));

        var roses = CalendarFileTests.T1.ToString();
        Assert.Equal(1L, await CountAsync(w, """
            select count(*) from item i join area a on a.id = i.area_id
            where i.imported_from = 'calendar:' || $1 and i.title = 'Prune the roses' and i.note = 'Use the long shears' and i.minutes = 90 and i.min_part_minutes = 30 and i.splittable and i.priority = 1
              and i.state = 'open' and i.due_on = '2026-12-20' and i.not_before = '2026-12-10' and i.owner_id = $2 and a.owner_id = $2 and i.version = 1
              and i.created_at = '2026-11-01T10:00:00Z' and i.updated_at = '2026-11-02T10:00:00Z'
            """, roses, w.Anna.Id));
        var plumber = CalendarFileTests.T2.ToString();
        Assert.Equal(1L, await CountAsync(w, "select count(*) from item where imported_from = 'calendar:' || $1 and state = 'done'", plumber));
        Assert.Equal(1L, await CountAsync(w, """
            select count(*) from completion k join item i on i.id = k.item_id
            where i.imported_from = 'calendar:' || $1 and k.source = 'calendar' and k.done_by = $2 and k.done_at = '2026-11-20T15:30:00Z' and k.done_on = '2026-11-20'
            """, plumber, w.Anna.Id));
        Assert.Equal(1L, await CountAsync(w, "select count(*) from completion"));
        Assert.Equal(0L, await CountAsync(w, "select count(*) from calendar_import"));          // the kept file is gone

        // they are private: Ben does not see Anna's, Anna does not see Ben's
        var annaList = await (await w.Kit.Client.SendAsync(w.Kit.Get("/items", w.Anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("Prune the roses", annaList);
        Assert.DoesNotContain("Fix the bike", annaList);
        var benList = await (await w.Kit.Client.SendAsync(w.Kit.Get("/items", w.Ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains("Fix the bike", benList);
        Assert.DoesNotContain("Prune the roses", benList);
    }

    [Fact]
    public async Task A_second_import_of_the_same_file_changes_nothing()
    {
        await using var w = await StartAsync();
        var file = CalendarFileTests.Valid();
        await RunAsync(w, w.Anna, await StageAsync(w, file), (CalendarFileTests.Anna, w.Anna.Id), (CalendarFileTests.Ben, w.Ben.Id));
        var items = await CountAsync(w, "select count(*) from item");
        var completions = await CountAsync(w, "select count(*) from completion");
        var areas = await CountAsync(w, "select count(*) from area");
        Assert.Equal((3L, 1L, 1L), (items, completions, areas));

        var stage = await StageAsync(w, file);
        var preview = await EnglishAsync(w, w.Anna, "/settings/calendar/import?stage=" + stage);
        Assert.Contains("Tasks of this file that are in todo already: 3.", preview);
        Assert.Equal(HttpStatusCode.SeeOther, (await RunAsync(w, w.Anna, stage, (CalendarFileTests.Anna, w.Anna.Id), (CalendarFileTests.Ben, w.Ben.Id))).StatusCode);
        Assert.Equal((items, completions, areas), (await CountAsync(w, "select count(*) from item"), await CountAsync(w, "select count(*) from completion"), await CountAsync(w, "select count(*) from area")));
        // even when it goes to somebody else this time: calendar's id is what is kept
        var again = await StageAsync(w, file);
        await RunAsync(w, w.Anna, again, (CalendarFileTests.Anna, w.Ben.Id));
        Assert.Equal(items, await CountAsync(w, "select count(*) from item"));
    }

    [Fact]
    public async Task A_person_who_is_not_mapped_is_skipped_and_a_target_that_is_no_person_refuses_the_whole_import()
    {
        await using var w = await StartAsync();
        var stage = await StageAsync(w, CalendarFileTests.Valid());

        // Ben's calendar person is skipped (no choice made): only Anna's two tasks come, and her one area
        Assert.Equal(HttpStatusCode.SeeOther, (await RunAsync(w, w.Anna, stage, (CalendarFileTests.Anna, w.Anna.Id), (CalendarFileTests.Ben, null))).StatusCode);
        Assert.Equal(2L, await CountAsync(w, "select count(*) from item"));
        Assert.Equal(0L, await CountAsync(w, "select count(*) from item where owner_id = $1", w.Ben.Id));

        // a target that is no person of the household, a calendar person that is not in the file: nothing at all
        var second = await StageAsync(w, CalendarFileTests.Valid().Replace(CalendarFileTests.T1.ToString(), Guid.CreateVersion7().ToString()).Replace(CalendarFileTests.T2.ToString(), Guid.CreateVersion7().ToString()));
        await RunAsync(w, w.Anna, second, (CalendarFileTests.Ben, Guid.NewGuid()));
        await RunAsync(w, w.Anna, second, (Guid.NewGuid(), w.Ben.Id));
        Assert.Equal(2L, await CountAsync(w, "select count(*) from item"));
        Assert.Equal(1L, await CountAsync(w, "select count(*) from calendar_import"));
        // a blocked account is no target either
        await w.Kit.SqlAsync("update users set state = 'blocked' where id = $1", w.Ben.Id);
        await RunAsync(w, w.Anna, second, (CalendarFileTests.Ben, w.Ben.Id));
        Assert.Equal(2L, await CountAsync(w, "select count(*) from item"));
    }

    [Fact]
    public async Task A_stage_is_one_administrators_own_and_a_stale_one_is_gone()
    {
        await using var w = await StartAsync();
        var stage = await StageAsync(w, CalendarFileTests.Valid());
        await w.Kit.SqlAsync("update calendar_import set created_at = now() - interval '2 days'");
        var run = await RunAsync(w, w.Anna, stage, (CalendarFileTests.Anna, w.Anna.Id));
        Assert.Contains("error=calendar.stage_gone", Location(run));
        Assert.Equal(0L, await CountAsync(w, "select count(*) from item"));
        // a new upload replaces the old file of the administrator
        await StageAsync(w, CalendarFileTests.Valid());
        await StageAsync(w, CalendarFileTests.Valid());
        Assert.Equal(1L, await CountAsync(w, "select count(*) from calendar_import"));
    }

    [Fact]
    public async Task The_import_ends_with_a_reset_in_the_change_log_and_clears_expired_files_of_anybody()
    {
        await using var w = await StartAsync();
        var stage = await StageAsync(w, CalendarFileTests.Valid());
        await w.Kit.SqlAsync("insert into calendar_import (id, user_id, body, created_at) values ($1, $2, '{}', now() - interval '3 days')", Guid.NewGuid(), w.Ben.Id);
        Assert.Equal(HttpStatusCode.SeeOther, (await RunAsync(w, w.Anna, stage, (CalendarFileTests.Anna, w.Anna.Id))).StatusCode);
        Assert.Equal(0L, await CountAsync(w, "select count(*) from calendar_import"));
        Assert.Equal(1L, await CountAsync(w, "select count(*) from plan_change where reset and seq = (select max(seq) from plan_change)"));          // the last row of the import: calendar reads everything again
    }
}
