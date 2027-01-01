using System.Net;
using System.Text.Json;

namespace Todo.Tests;

/// <summary>
/// The planned slot and the take-back of calendar's tick (docs/ARCHITECTURE.md, section 9), against a real PostgreSQL: the slot is stored per person and shown to that person alone (rows, item page, read_item), the same span again
/// changes nothing, every way an item leaves the plan clears it, and "undone" removes only calendar's own completion of that person, only while it is the newest.
/// </summary>
public class CalendarSlotTests
{
    private static string In(int days, int hour) => DateTime.UtcNow.Date.AddDays(days).AddHours(hour).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");



    private static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> PlanCall(CalendarDoorTests.World w, Guid item, string sub, string? start, string? end, string occurrence)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/items/{item}/{occurrence}/progress") { Content = JsonContent(new { sub, state = "planned", start, end }) };
        request.Headers.Authorization = new("Bearer", w.Key);
        var response = await w.Kit.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : default, text);
    }

    private static HttpContent JsonContent(object body) => System.Net.Http.Json.JsonContent.Create(body);

    private static Task<long> SlotsAsync(CalendarDoorTests.World w, Guid item) => CalendarDoorTests.CountAsync(w.Kit, "select count(*) from plan_slot where item_id = $1", item);

    private static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> StateAsync(CalendarDoorTests.World w, Guid item, string sub, string state, string occurrence = "-")
    {
        var r = await CalendarDoorTests.ProgressAsync(w, item, occurrence, sub, state);
        return r;
    }

    private static string Changed(JsonElement b) => b.GetProperty("state").GetString() + "/" + b.GetProperty("changed").GetBoolean();

    [Fact]
    public async Task Planned_with_a_span_stores_it_the_same_span_again_changes_nothing_and_a_new_span_replaces_it()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var item = await CalendarDoorTests.TaskAsync(w.Kit, w.Anna.Id, "Plan me");
        var first = await PlanCall(w, item, "sub-anna", In(1, 9), In(1, 10), "-");
        Assert.Equal((HttpStatusCode.OK, "planned/True"), (first.Status, Changed(first.Body)));
        var again = await PlanCall(w, item, "sub-anna", In(1, 9), In(1, 10), "-");
        Assert.Equal("planned/False", Changed(again.Body));
        Assert.Equal(1L, await SlotsAsync(w, item));
        var moved = await PlanCall(w, item, "sub-anna", In(1, 11), In(1, 12), "-");
        Assert.Equal("planned/True", Changed(moved.Body));
        Assert.Equal(1L, await SlotsAsync(w, item));
        Assert.Equal(11, Convert.ToInt32(await w.Kit.SqlAsync("select extract(hour from start_at at time zone 'UTC')::int from plan_slot where item_id = $1", item)));
        Assert.Equal(1, await w.Kit.SqlAsync("select version from item where id = $1", item));       // a slot never changes the item
    }

    [Fact]
    public async Task A_span_that_is_wrong_is_a_400_that_names_the_field_and_stores_nothing()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var item = await CalendarDoorTests.TaskAsync(w.Kit, w.Anna.Id, "Plan me");
        foreach (var (start, end, field) in new (string?, string?, string)[]
        {
            (In(1, 10), In(1, 9), "end"),                  // end before start
            (In(1, 10), In(1, 10), "end"),                 // empty
            (In(1, 0), In(2, 1), "end"),                   // more than 24 hours
            (In(1, 9), null, "end"),                       // one end only
            (null, In(1, 9), "start"),
            (In(-800, 9), In(-800, 10), "start"),          // far back
            (In(900, 9), In(900, 10), "start"),            // far ahead
        })
        {
            var r = await PlanCall(w, item, "sub-anna", start, end, "-");
            Assert.Equal(HttpStatusCode.BadRequest, r.Status);
            Assert.Contains($"\"{field}\"", r.Text);
        }
        // a span with another state
        var skip = await w.Kit.Client.SendAsync(new HttpRequestMessage(HttpMethod.Put, $"/api/v1/items/{item}/-/progress") { Headers = { Authorization = new("Bearer", w.Key) }, Content = JsonContent(new { sub = "sub-anna", state = "done", start = In(1, 9), end = In(1, 10) }) });
        Assert.Equal(HttpStatusCode.BadRequest, skip.StatusCode);
        Assert.Equal(0L, await SlotsAsync(w, item));
        Assert.Equal(0L, await CalendarDoorTests.CountAsync(w.Kit, "select count(*) from completion"));
    }

    [Fact]
    public async Task Planned_without_a_span_and_skipped_clear_the_slot()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var item = await CalendarDoorTests.TaskAsync(w.Kit, w.Anna.Id, "Plan me");
        await PlanCall(w, item, "sub-anna", In(1, 9), In(1, 10), "-");
        Assert.Equal("planned/True", Changed((await PlanCall(w, item, "sub-anna", null, null, "-")).Body));
        Assert.Equal(0L, await SlotsAsync(w, item));
        await PlanCall(w, item, "sub-anna", In(1, 9), In(1, 10), "-");
        Assert.Equal("skipped/True", Changed((await StateAsync(w, item, "sub-anna", "skipped")).Body));
        Assert.Equal(0L, await SlotsAsync(w, item));
        Assert.Equal("skipped/False", Changed((await StateAsync(w, item, "sub-anna", "skipped")).Body));
    }

    [Fact]
    public async Task A_slot_is_cleared_by_a_tick_of_the_page_by_calendars_done_a_new_due_day_the_bin_and_a_drop()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var k = w.Kit;
        async Task<Guid> Planned(string title)
        {
            var id = await CalendarDoorTests.TaskAsync(k, w.Anna.Id, title);
            Assert.Equal("planned/True", Changed((await PlanCall(w, id, "sub-anna", In(1, 9), In(1, 10), "-")).Body));
            Assert.Equal(1L, await SlotsAsync(w, id));
            return id;
        }
        var ticked = await Planned("ticked on the page");
        await k.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, entered_at, source) values ($1, $2, $3, current_date, now(), now(), 'tap')", Guid.CreateVersion7(), ticked, w.Anna.Id);
        await k.SqlAsync("update item set state = 'done' where id = $1", ticked);
        Assert.Equal(0L, await SlotsAsync(w, ticked));

        var byCalendar = await Planned("done by calendar");
        Assert.Equal("done/True", Changed((await StateAsync(w, byCalendar, "sub-anna", "done")).Body));
        Assert.Equal(0L, await SlotsAsync(w, byCalendar));

        var moved = await Planned("new due day");
        await k.SqlAsync("update item set due_on = due_on + 1 where id = $1", moved);
        Assert.Equal(0L, await SlotsAsync(w, moved));

        var binned = await Planned("in the bin");
        await k.SqlAsync("update item set deleted_at = now() where id = $1", binned);
        Assert.Equal(0L, await SlotsAsync(w, binned));

        var dropped = await Planned("dropped");
        await k.SqlAsync("update item set state = 'dropped' where id = $1", dropped);
        Assert.Equal(0L, await SlotsAsync(w, dropped));

        // a title or a priority is no new day: the slot stays
        var stays = await Planned("only renamed");
        await k.SqlAsync("update item set title = 'renamed', priority = 1 where id = $1", stays);
        Assert.Equal(1L, await SlotsAsync(w, stays));
        // a slot is not stored for an item that is done, and goes with the item
        Assert.Equal("planned/False", Changed((await PlanCall(w, ticked, "sub-anna", In(1, 9), In(1, 10), "-")).Body));
        await k.SqlAsync("delete from item where id = $1", stays);
        Assert.Equal(0L, await SlotsAsync(w, stays));
    }

    [Fact]
    public async Task A_chore_slot_is_per_occurrence_and_goes_when_that_occurrence_is_done()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var k = w.Kit;
        var chore = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, 'Chore', 'every', 1, 'day', current_date)", chore, w.Anna.Id);
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        Assert.Equal(HttpStatusCode.BadRequest, (await PlanCall(w, chore, "sub-anna", In(1, 9), In(1, 10), "-")).Status);          // a chore is named by its day
        Assert.Equal("planned/True", Changed((await PlanCall(w, chore, "sub-anna", In(1, 9), In(1, 10), today)).Body));
        Assert.Equal("done/True", Changed((await StateAsync(w, chore, "sub-anna", "done", today)).Body));
        Assert.Equal(0L, await SlotsAsync(w, chore));
    }

    [Fact]
    public async Task Person_Bs_slot_never_shows_to_A_in_the_rows_the_item_page_or_read_item_and_A_sees_their_own()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var k = w.Kit;
        var shared = await CalendarDoorTests.TaskAsync(k, null, "Household chore thing");       // the household's: both see it
        Assert.Equal("planned/True", Changed((await PlanCall(w, shared, "sub-ben", In(1, 12), In(1, 13), "-")).Body));
        var benToken = await ToolTests.TokenAsync(k, w.Ben.Id);
        var annaToken = await ToolTests.TokenAsync(k, w.Anna.Id);

        async Task<string> Page(string path, string cookie) => await (await k.Client.SendAsync(k.Get(path, cookie))).Content.ReadAsStringAsync();
        // "fest im Kalender" is a choice of the repeat row, not a slot
        static bool Shows(string html) => html.Replace("fest im Kalender", "", StringComparison.Ordinal) is var rest && (rest.Contains("im Kalender", StringComparison.OrdinalIgnoreCase) || rest.Contains("in calendar", StringComparison.OrdinalIgnoreCase));

        foreach (var path in new[] { "/items", "/upcoming", "/", "/inbox", $"/items/{shared}/window", $"/items/{shared}/history" })
        {
            Assert.False(Shows(await Page(path, w.Anna.Token)), "Anna must not see Ben's slot on " + path);
        }
        Assert.True(Shows(await Page("/", w.Ben.Token)));
        Assert.True(Shows(await Page($"/items/{shared}/history", w.Ben.Token)));
        Assert.True(Shows(await Page("/", w.Ben.Token)));

        var annaRead = await ToolReadTests.CallAsync(k, annaToken, "read_item", new { id = shared });
        var benRead = await ToolReadTests.CallAsync(k, benToken, "read_item", new { id = shared });
        Assert.False(annaRead.Error);
        Assert.False(JsonDocument.Parse(annaRead.Text).RootElement.TryGetProperty("plannedSlot", out var none) && none.ValueKind != JsonValueKind.Null);      // a null is left out of the answer
        var slot = JsonDocument.Parse(benRead.Text).RootElement.GetProperty("plannedSlot");
        Assert.Equal(JsonValueKind.Object, slot.ValueKind);
        Assert.True(slot.TryGetProperty("start", out _) && slot.TryGetProperty("end", out _));

        // Anna plans it too: each sees only their own span
        await PlanCall(w, shared, "sub-anna", In(2, 15), In(2, 16), "-");
        var annaAgain = JsonDocument.Parse((await ToolReadTests.CallAsync(k, annaToken, "read_item", new { id = shared })).Text).RootElement.GetProperty("plannedSlot");
        Assert.NotEqual(slot.GetProperty("start").GetString(), annaAgain.GetProperty("start").GetString());
    }

    [Fact]
    public async Task Undone_takes_back_only_calendars_own_completion_of_that_person_and_only_the_newest()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var k = w.Kit;
        var task = await CalendarDoorTests.TaskAsync(k, null, "Household task");
        Assert.Equal("done/True", Changed((await StateAsync(w, task, "sub-anna", "done")).Body));
        Assert.Equal("done", await k.SqlAsync("select state from item where id = $1", task));

        // Ben cannot take back Anna's tick: nothing of his own to take back
        Assert.Equal("done/False", Changed((await StateAsync(w, task, "sub-ben", "undone")).Body));
        Assert.Equal(1L, await CalendarDoorTests.CountAsync(k, "select count(*) from completion where item_id = $1", task));

        var back = await StateAsync(w, task, "sub-anna", "undone");
        Assert.Equal((HttpStatusCode.OK, "open/True"), (back.Status, Changed(back.Body)));
        Assert.Equal(0L, await CalendarDoorTests.CountAsync(k, "select count(*) from completion where item_id = $1", task));
        Assert.Equal("open", await k.SqlAsync("select state from item where id = $1", task));
        Assert.Equal(1L, await CalendarDoorTests.CountAsync(k, "select count(*) from completion_trash where item_id = $1 and source = 'calendar'", task));
        Assert.Equal("open/False", Changed((await StateAsync(w, task, "sub-anna", "undone")).Body));            // nothing left to take back

        // a tick of the page is never removed
        var page = await CalendarDoorTests.TaskAsync(k, w.Anna.Id, "Ticked on the page");
        await k.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, entered_at, source) values ($1, $2, $3, current_date, now(), now(), 'tap')", Guid.CreateVersion7(), page, w.Anna.Id);
        await k.SqlAsync("update item set state = 'done' where id = $1", page);
        Assert.Equal("done/False", Changed((await StateAsync(w, page, "sub-anna", "undone")).Body));
        Assert.Equal(1L, await CalendarDoorTests.CountAsync(k, "select count(*) from completion where item_id = $1", page));

        // a chore ticked by calendar, then a newer tick of the page: calendar's is no longer the newest
        var chore = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, 'Chore', 'every', 1, 'day', current_date - 3)", chore, w.Anna.Id);
        var due = (string)(await k.SqlAsync("select to_char(current_date - 3, 'YYYY-MM-DD')"))!;
        Assert.Equal("done/True", Changed((await StateAsync(w, chore, "sub-anna", "done", due)).Body));
        await k.SqlAsync("insert into completion (id, item_id, done_by, done_on, done_at, entered_at, source) values ($1, $2, $3, current_date, now() + interval '1 second', now(), 'tap')", Guid.CreateVersion7(), chore, w.Anna.Id);
        var conflict = await StateAsync(w, chore, "sub-anna", "undone", due);
        Assert.Equal(HttpStatusCode.Conflict, conflict.Status);
        Assert.Contains("item.changed", conflict.Text);
        Assert.Equal(2L, await CalendarDoorTests.CountAsync(k, "select count(*) from completion where item_id = $1", chore));
    }

    [Fact]
    public async Task Undone_and_planned_follow_the_person_rules_of_done()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var k = w.Kit;
        var mine = await CalendarDoorTests.TaskAsync(k, w.Anna.Id, "Anna private");
        Assert.Equal(HttpStatusCode.NotFound, (await StateAsync(w, mine, "sub-ben", "undone")).Status);          // not visible to Ben
        Assert.Equal(HttpStatusCode.NotFound, (await PlanCall(w, mine, "sub-ben", In(1, 9), In(1, 10), "-")).Status);
        Assert.Equal(0L, await SlotsAsync(w, mine));
        await k.SqlAsync("delete from person_plan where user_id = $1", w.Anna.Id);        // the switch off
        var off = await StateAsync(w, mine, "sub-anna", "undone");
        Assert.Equal(HttpStatusCode.Forbidden, off.Status);
        Assert.Contains("plan.off", off.Text);
        var offPlan = await PlanCall(w, mine, "sub-anna", In(1, 9), In(1, 10), "-");
        Assert.Equal(HttpStatusCode.Forbidden, offPlan.Status);
        Assert.Contains("plan.off", offPlan.Text);
        Assert.Equal(HttpStatusCode.Forbidden, (await StateAsync(w, mine, "sub-cleo", "undone")).Status);        // Cleo: the switch was never on
    }
}
