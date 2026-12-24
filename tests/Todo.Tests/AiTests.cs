using System.Net;
using Base.Core;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using Todo.Ai;

namespace Todo.Tests;

/// <summary>A stand-in for the hub: answers what the test queued, records what it was asked (purpose and text) so a test can look at what the AI was shown.</summary>
internal sealed class FakeAi : IAiClient
{
    public bool Available = true, Configured = true;

    /// <summary>When set, the person's own switch is read instead of <see cref="Available"/>.</summary>
    public Func<Guid, Task<bool>>? Switch;
    public readonly Queue<Result<string>> Answers = new();
    public readonly List<(string Purpose, string System, string Text)> Asked = [];

    public Task<bool> AvailableAsync(Guid user, CancellationToken ct) => Switch is null ? Task.FromResult(Available) : Switch(user);

    public Task<bool> ConfiguredAsync(CancellationToken ct) => Task.FromResult(Configured);

    public Task<Result<string>> AskAsync(Guid user, string purpose, string system, string text, int maxTokens, CancellationToken ct)
    {
        Asked.Add((purpose, system, text));
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : AiCodes.OffError());
    }

    public string AllText => string.Join('\n', Asked.Select(a => a.Text));
}

/// <summary>
/// The AI against a real PostgreSQL and the app in memory, with a fake hub (docs/ARCHITECTURE.md, section 13): a proposal saves nothing, the confirmation saves exactly what was shown, the AI is shown only what the asking person may see, the weekly card is made once
/// per person and week, and a wrong answer leaves everything as it was.
/// </summary>
public class AiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class World : IAsyncDisposable
    {
        public AppKit Kit = null!;
        public FakeAi Ai = null!;
        public (Guid Id, string Token) Anna, Ben;
        public ValueTask DisposeAsync() => Kit.DisposeAsync();
    }

    private static async Task<World> StartAsync()
    {
        var w = new World { Ai = new FakeAi() };
        w.Kit = await AppKit.StartAsync(background: false, more: b => b.Services.AddSingleton<IAiClient>(w.Ai));
        w.Anna = await w.Kit.AddPersonAsync("anna", "admin");
        w.Ben = await w.Kit.AddPersonAsync("ben", "member");
        return w;
    }

    /// <summary>Makes the AI usable for a person the way the page reads it: the AI's connection is complete and the person switched the AI on (the fake client's own flag is not what the pages read).</summary>
    private static async Task UseAiAsync(World w, Guid person)
    {
        await w.Kit.App.Services.GetRequiredService<HubKeyStore>().SaveAiAsync("https://ai.example.com", null, "test-key", Ct);
        await w.Kit.SqlAsync("insert into user_settings (user_id, key, value) values ($1, 'ai.enabled', 'true'::jsonb)", person);
    }

    [Theory]
    [InlineData("no hub")]
    [InlineData("off")]
    [InlineData("on")]
    public async Task The_keys_of_the_ai_are_there_once_a_hub_is_and_say_when_the_person_has_to_switch_it_on(string state)
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = Guid.CreateVersion7();
        await k.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Paint the fence', current_date)", item, w.Anna.Id);
        if (state == "off") await k.App.Services.GetRequiredService<HubKeyStore>().SaveAiAsync("https://ai.example.com", null, "test-key", Ct);
        if (state == "on") await UseAiAsync(w, w.Anna.Id);

        var today = await BodyAsync(await k.Client.SendAsync(k.Get("/", w.Anna.Token)));
        var page = await BodyAsync(await k.Client.SendAsync(k.Get($"/items/{item}", w.Anna.Token)));
        foreach (var (html, at) in new[] { (today, "/ai/new"), (page, "/steps-ai"), (page, "/fill-ai") }) Assert.Equal(state != "no hub", html.Contains(at));
        foreach (var at in new[] { "/ai/new", $"/items/{item}/steps-ai", $"/items/{item}/fill-ai" })
            Assert.Equal(state == "off", (await BodyAsync(await k.Client.SendAsync(k.Get(at, w.Anna.Token)))).Contains("value=\"on\""));
        Assert.Empty(w.Ai.Asked);
        if (state != "off") return;

        // the press switches on for this person only and goes on at once
        w.Ai.Answers.Enqueue("""{"steps":[{"title":"Buy paint","minutes":20}]}""");
        var steps = await BodyAsync(await k.PostAsync($"/items/{item}/steps-ai", w.Anna.Token, ("step", "on")));
        Assert.Contains("Buy paint", steps);
        Assert.Single(w.Ai.Asked);
        Assert.Equal(1L, await k.SqlAsync("select count(*) from user_settings where key = 'ai.enabled' and value = 'true'::jsonb"));
        Assert.DoesNotContain("value=\"on\"", await BodyAsync(await k.Client.SendAsync(k.Get("/ai/new", w.Anna.Token))));
        Assert.Contains("value=\"on\"", await BodyAsync(await k.Client.SendAsync(k.Get("/ai/new", w.Ben.Token))));
    }

    private static async Task<string> BodyAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(Ct);

    private static async Task<long> CountAsync(AppKit k, string sql, params object?[] args) => Convert.ToInt64(await k.SqlAsync(sql, args));

    private static Task<object?> ItemAsync(AppKit k, Guid id, Guid? owner, string title, string extra = "") =>
        k.SqlAsync($"insert into item (id, owner_id, title {(extra.Length > 0 ? ", " + extra.Split('=')[0] : "")}) values ($1, $2, $3 {(extra.Length > 0 ? ", " + extra.Split('=')[1] : "")})", id, owner, title);

    [Fact]
    public async Task Asking_for_a_proposal_saves_nothing_and_the_ai_is_shown_only_the_areas_of_the_asking_person()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Bathroom'), ($2, $3, 'Annas corner'), ($4, $5, 'Bens secret area')", Guid.NewGuid(), Guid.NewGuid(), w.Anna.Id, Guid.NewGuid(), w.Ben.Id);
        w.Ai.Answers.Enqueue("""{"title":"Clean the bathroom","area":"Bathroom","minutes":30,"kind":"chore","rhythm":{"type":"weekdays","days":["sat"]}}""");
        var r = await k.PostAsync("/ai/new", w.Anna.Token, ("step", "ask"), ("text", "Clean the bathroom every Saturday, 30 minutes"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var page = await BodyAsync(r);
        Assert.Contains("Clean the bathroom", page);
        Assert.Contains("Gespeichert wird erst", page);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item"));
        var asked = Assert.Single(w.Ai.Asked);
        Assert.Equal("todo.item", asked.Purpose);
        Assert.Contains("Bathroom", asked.Text);
        Assert.Contains("Annas corner", asked.Text);
        Assert.DoesNotContain("Bens secret area", asked.Text);
    }

    [Fact]
    public async Task A_proposal_without_an_area_starts_on_household_and_with_a_private_area_on_mine()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Annas corner')", Guid.NewGuid(), w.Anna.Id);
        w.Ai.Answers.Enqueue("""{"title":"Water the plants","minutes":10,"kind":"chore","rhythm":{"type":"weekdays","days":["sat"]}}""");
        var none = await BodyAsync(await k.PostAsync("/ai/new", w.Anna.Token, ("step", "ask"), ("text", "Water the plants")));
        Assert.Matches("value=\"household\"[^>]*checked", none);
        w.Ai.Answers.Enqueue("""{"title":"Tidy my desk","area":"Annas corner","minutes":10,"kind":"chore","rhythm":{"type":"weekdays","days":["sat"]}}""");
        var priv = await BodyAsync(await k.PostAsync("/ai/new", w.Anna.Token, ("step", "ask"), ("text", "Tidy my desk")));
        Assert.Matches("value=\"mine\"[^>]*checked", priv);
    }

    [Fact]
    public async Task A_wrong_answer_gives_a_short_message_and_saves_nothing()
    {
        await using var w = await StartAsync();
        w.Ai.Answers.Enqueue("Sure, I made an item for you!");
        var r = await w.Kit.PostAsync("/ai/new", w.Anna.Token, ("step", "ask"), ("text", "Water the plants"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        var body = await BodyAsync(r);
        Assert.Contains("nicht zu gebrauchen", body);
        Assert.Equal(0L, await CountAsync(w.Kit, "select count(*) from item"));
    }

    [Fact]
    public async Task Taking_over_saves_exactly_what_the_person_kept_and_changed()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var area = Guid.NewGuid();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Bathroom')", area);
        // the person changed the proposal's title and size before taking it over; what is posted is what is saved
        var r = await k.PostAsync("/ai/new", w.Anna.Token, ("step", "take"), ("title", "Clean the bathroom thoroughly"), ("whose", "household"), ("area", area.ToString()),
            ("comes", "weekdays"), ("n", "1"), ("unit", "week"), ("d6", "1"), ("minutes", "45"));
        Assert.Equal(HttpStatusCode.SeeOther, r.StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where title = 'Clean the bathroom thoroughly' and area_id = $1 and minutes = 45 and rule_kind = 'weekdays' and rule_days = 32 and owner_id is null", area));
        Assert.Empty(w.Ai.Asked);
        // a wrong field is named and nothing is saved
        var bad = await k.PostAsync("/ai/new", w.Anna.Token, ("step", "take"), ("title", ""), ("whose", "household"), ("comes", "once"), ("minutes", "45"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item"));
    }

    [Fact]
    public async Task Steps_are_proposed_for_what_the_person_sees_and_only_the_kept_ones_are_taken_over_in_order_with_their_sizes()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var job = Guid.NewGuid();
        await ItemAsync(k, job, null, "Paint the hall");
        w.Ai.Answers.Enqueue("""{"steps":[{"title":"Buy paint","minutes":20},{"title":"Tape the edges","minutes":30},{"title":"Paint","minutes":120}]}""");
        var ask = await k.PostAsync($"/items/{job}/steps-ai", w.Anna.Token, ("step", "ask"));
        Assert.Equal(HttpStatusCode.OK, ask.StatusCode);
        Assert.Contains("Tape the edges", await BodyAsync(ask));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where parent_id is not null"));
        Assert.Contains("Paint the hall", w.Ai.AllText);

        var take = await k.PostAsync($"/items/{job}/steps-ai", w.Anna.Token, ("step", "take"), ("k1", "1"), ("t1", "Buy paint"), ("m1", "20"), ("t2", "Tape the edges"), ("m2", "30"), ("k3", "1"), ("t3", "Paint the hall, two coats"), ("m3", "150"));
        Assert.Equal(HttpStatusCode.SeeOther, take.StatusCode);
        Assert.Equal(["Buy paint:20:1", "Paint the hall, two coats:150:2"], await Rows(k, "select title || ':' || minutes || ':' || position from item where parent_id = $1 order by position", job));
        Assert.Equal("project", await k.SqlAsync("select holds from item where id = $1", job));
    }

    private static async Task<string[]> Rows(AppKit k, string sql, params object?[] args)
    {
        await using var c = await k.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var a in args) cmd.Parameters.Add(new Npgsql.NpgsqlParameter { Value = a });
        var rows = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(Ct);
        while (await r.ReadAsync(Ct)) rows.Add(r.GetString(0));
        return [.. rows];
    }

    [Fact]
    public async Task Another_persons_private_item_is_not_found_and_the_ai_is_not_asked()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var bens = Guid.NewGuid();
        await ItemAsync(k, bens, w.Ben.Id, "Surprise present for Anna");
        w.Ai.Answers.Enqueue("""{"steps":[{"title":"x"}]}""");
        w.Ai.Answers.Enqueue("""{"area":null,"minutes":10}""");
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{bens}/steps-ai", w.Anna.Token, ("step", "ask"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{bens}/fill-ai", w.Anna.Token, ("step", "ask"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{bens}/steps-ai", w.Anna.Token, ("step", "take"), ("k1", "1"), ("t1", "Hijack"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/items/{bens}/fill-ai", w.Anna.Token, ("step", "take"), ("minutes", "5"))).StatusCode);
        Assert.Empty(w.Ai.Asked);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where parent_id is not null"));
        Assert.Equal(DBNull.Value, await k.SqlAsync("select minutes from item where id = $1", bens));
    }

    [Fact]
    public async Task A_chore_and_a_checklist_take_no_steps()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var chore = Guid.NewGuid();
        await k.SqlAsync("insert into item (id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, 'Vacuum', 'every', 1, 'week', current_date)", chore);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await k.PostAsync($"/items/{chore}/steps-ai", w.Anna.Token, ("step", "ask"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await k.PostAsync($"/items/{chore}/steps-ai", w.Anna.Token, ("step", "take"), ("k1", "1"), ("t1", "Hose"))).StatusCode);
        Assert.Empty(w.Ai.Asked);
    }

    [Fact]
    public async Task The_fill_proposal_writes_only_what_is_still_missing_and_never_over_a_value()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var area = Guid.NewGuid();
        var item = Guid.NewGuid();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await k.SqlAsync("insert into item (id, title, minutes) values ($1, 'Mow the lawn', 30)", item);
        w.Ai.Answers.Enqueue("""{"area":"Garden","minutes":99}""");
        var ask = await k.PostAsync($"/items/{item}/fill-ai", w.Anna.Token, ("step", "ask"));
        Assert.Equal(HttpStatusCode.OK, ask.StatusCode);
        Assert.Equal(DBNull.Value, await k.SqlAsync("select area_id from item where id = $1", item));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/{item}/fill-ai", w.Anna.Token, ("step", "take"), ("area", area.ToString()), ("minutes", "99"))).StatusCode);
        Assert.Equal(area, await k.SqlAsync("select area_id from item where id = $1", item));
        Assert.Equal((short)30, await k.SqlAsync("select minutes from item where id = $1", item));          // the size was there: it stays
        // an item that lacks nothing is not asked about
        var before = w.Ai.Asked.Count;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await k.PostAsync($"/items/{item}/fill-ai", w.Anna.Token, ("step", "ask"))).StatusCode);
        Assert.Equal(before, w.Ai.Asked.Count);
        // a household item is never put into somebody's private area
        var mine = Guid.NewGuid();
        var other = Guid.NewGuid();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Annas private')", mine, w.Anna.Id);
        await k.SqlAsync("insert into item (id, title) values ($1, 'Household thing')", other);
        await k.PostAsync($"/items/{other}/fill-ai", w.Anna.Token, ("step", "take"), ("area", mine.ToString()));
        Assert.Equal(DBNull.Value, await k.SqlAsync("select area_id from item where id = $1", other));
    }

    [Fact]
    public async Task The_fill_page_asks_on_load_only_when_the_persons_switch_is_on()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = Guid.NewGuid();
        await k.SqlAsync("insert into item (id, title) values ($1, 'Mow the lawn')", item);
        await UseAiAsync(w, w.Anna.Id);
        await k.PostAsync("/settings/ai-todo", w.Anna.Token, ("weekly", "1"));                    // suggest is not posted: off
        Assert.DoesNotContain("nicht zur Verfügung", await BodyAsync(await k.Client.SendAsync(k.Get($"/items/{item}/fill-ai", w.Anna.Token))));          // the AI is usable for her now
        w.Ai.Answers.Enqueue("""{"area":null,"minutes":20}""");
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/fill-ai?auto=1", w.Anna.Token))).StatusCode);
        Assert.Empty(w.Ai.Asked);                                                                  // switched off: nothing went to the AI
        await k.PostAsync("/settings/ai-todo", w.Anna.Token, ("suggest", "1"), ("weekly", "1"));
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/fill-ai?auto=1", w.Anna.Token))).StatusCode);
        Assert.Single(w.Ai.Asked);
        Assert.Equal(HttpStatusCode.OK, (await k.Client.SendAsync(k.Get($"/items/{item}/fill-ai?auto=1", w.Anna.Token))).StatusCode);          // a reload or a typed address: remembered, not asked again
        Assert.Single(w.Ai.Asked);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from ai_fill_asked where item_id = $1 and user_id = $2", item, w.Anna.Id));
    }

    [Fact]
    public async Task A_chore_line_on_the_weekly_card_has_no_today_button_and_a_posted_today_changes_nothing()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var chore = Guid.NewGuid();
        var task = Guid.NewGuid();
        await k.SqlAsync("insert into item (id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, 'Water the plants', 'every', 30, 'day', current_date - 90)", chore);
        await k.SqlAsync("insert into item (id, title, due_on) values ($1, 'Fix the shelf', current_date - 30)", task);
        w.Ai.Answers.Enqueue("""{"hints":[]}""");
        await k.App.Services.GetRequiredService<WeekCardRound>().RunAsync(DateTimeOffset.UtcNow, Ct);
        var choreEntry = (Guid)(await k.SqlAsync("select id from ai_week_entry where user_id = $1 and item_id = $2", w.Anna.Id, chore))!;
        var taskEntry = (Guid)(await k.SqlAsync("select id from ai_week_entry where user_id = $1 and item_id = $2", w.Anna.Id, task))!;
        var body = await BodyAsync(await k.Client.SendAsync(k.Get("/", w.Anna.Token)));
        Assert.Equal(3, body.Split($"/ai/week/{taskEntry}").Length - 1);                             // the task keeps today, later, drop
        Assert.Equal(2, body.Split($"/ai/week/{choreEntry}").Length - 1);                            // the chore: later, drop
        var before = await k.SqlAsync("select starts_on from item where id = $1", chore);
        Assert.Equal(HttpStatusCode.Conflict, (await k.PostAsync($"/ai/week/{choreEntry}", w.Anna.Token, ("act", "today"), ("next", "/"))).StatusCode);
        Assert.Equal(before, await k.SqlAsync("select starts_on from item where id = $1", chore));
        Assert.Equal("open", await k.SqlAsync("select state from ai_week_entry where id = $1", choreEntry));
    }

    [Fact]
    public async Task The_cards_later_and_a_bulk_move_to_the_same_day_give_the_same_columns_for_a_task_and_a_chore()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var (taskA, taskB, choreA, choreB) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        foreach (var id in new[] { taskA, taskB })
            await k.SqlAsync("insert into item (id, title, due_on, not_before) values ($1, 'Fix the shelf', current_date - 30, current_date + 60)", id);
        foreach (var id in new[] { choreA, choreB })
            await k.SqlAsync("insert into item (id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, 'Water the plants', 'every', 30, 'day', current_date - 90)", id);
        w.Ai.Answers.Enqueue("""{"hints":[]}""");
        await k.App.Services.GetRequiredService<WeekCardRound>().RunAsync(DateTimeOffset.UtcNow, Ct);
        foreach (var id in new[] { taskA, choreA })           // the card's "later" on one of each kind
        {
            var entry = (Guid)(await k.SqlAsync("select id from ai_week_entry where user_id = $1 and item_id = $2", w.Anna.Id, id))!;
            Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/ai/week/{entry}", w.Anna.Token, ("act", "later"), ("next", "/"))).StatusCode);
        }
        var day = ((DateOnly)(await k.SqlAsync("select due_on from item where id = $1", taskA))!).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        // the bulk move of the other two to that same day
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/items/bulk/move?id={taskB}", w.Anna.Token, ("id", taskB.ToString()), ("id", choreB.ToString()), ("day", day))).StatusCode);
        const string cols = "select coalesce(due_on::text, '-') || '|' || coalesce(starts_on::text, '-') || '|' || coalesce(not_before::text, '-') || '|' || version::text from item where id = $1";
        Assert.Equal(await k.SqlAsync(cols, taskA), await k.SqlAsync(cols, taskB));
        Assert.Equal(await k.SqlAsync(cols, choreA), await k.SqlAsync(cols, choreB));
        Assert.Equal(day, ((DateOnly)(await k.SqlAsync("select starts_on from item where id = $1", choreB))!).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Assert.StartsWith(day + "|-|" + day, (string)(await k.SqlAsync(cols, taskB))!);          // the task's not-before is pulled back to the day
    }

    [Fact]
    public async Task The_weekly_card_is_made_once_per_person_and_week_from_what_the_person_sees_and_the_ai_sees_no_other_persons_private_item()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var late = Guid.NewGuid();
        var bens = Guid.NewGuid();
        await k.SqlAsync("insert into item (id, title, due_on) values ($1, 'Fix the shelf', current_date - 30)", late);
        await k.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Private matter of Ben', current_date - 40)", bens, w.Ben.Id);
        await k.SqlAsync("insert into item (id, title, due_on) values ($1, 'Not yet late', current_date - 3)", Guid.NewGuid());
        w.Ai.Answers.Enqueue("""{"hints":[{"id":1,"hint":"Start with one screw."}]}""");          // for Ben, who has two entries: asked first (the order of ids is by person)
        w.Ai.Answers.Enqueue("""{"hints":[{"id":1,"hint":"Start with one screw."}]}""");
        var round = k.App.Services.GetRequiredService<WeekCardRound>();
        await round.RunAsync(DateTimeOffset.UtcNow, Ct);
        await round.RunAsync(DateTimeOffset.UtcNow, Ct);
        await round.RunAsync(DateTimeOffset.UtcNow.AddMinutes(5), Ct);
        Assert.Equal(2L, await CountAsync(k, "select count(*) from ai_week_card"));
        Assert.Equal(2, w.Ai.Asked.Count);                                                          // once per person, however many rounds
        var annas = w.Ai.Asked.Single(a => !a.Text.Contains("Private matter of Ben"));
        Assert.Contains("Fix the shelf", annas.Text);
        Assert.DoesNotContain("Private matter", annas.Text);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from ai_week_entry where user_id = $1", w.Anna.Id));
        Assert.Equal(2L, await CountAsync(k, "select count(*) from ai_week_entry where user_id = $1", w.Ben.Id));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from ai_week_entry where user_id = $1 and item_id = $2", w.Anna.Id, bens));
        Assert.Equal("Start with one screw.", await k.SqlAsync("select hint from ai_week_entry where user_id = $1", w.Anna.Id));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from ai_week_entry where user_id = $1 and hint is not null", w.Ben.Id));       // the answer named number 1 only
    }

    private static async Task<(World W, Guid Item, Guid Entry)> CardAsync()
    {
        var w = await StartAsync();
        var item = Guid.NewGuid();
        await w.Kit.SqlAsync("insert into item (id, title, due_on) values ($1, 'Fix the shelf', current_date - 30)", item);
        w.Ai.Answers.Enqueue("""{"hints":[{"id":1,"hint":"Start with one screw."}]}""");
        await w.Kit.App.Services.GetRequiredService<WeekCardRound>().RunAsync(DateTimeOffset.UtcNow, Ct);
        var entry = (Guid)(await w.Kit.SqlAsync("select id from ai_week_entry where user_id = $1", w.Anna.Id))!;
        return (w, item, entry);
    }

    [Fact]
    public async Task Today_shows_the_card_of_the_person_and_the_three_buttons_edit_the_item_and_archive_can_be_put_back()
    {
        var (w, item, entry) = await CardAsync();
        await using var _ = w;
        var k = w.Kit;
        var today = await BodyAsync(await k.Client.SendAsync(k.Get("/", w.Anna.Token)));
        Assert.Contains("Liegen geblieben", today);
        Assert.Contains("Fix the shelf", today);
        Assert.Contains("Start with one screw.", today);
        Assert.DoesNotContain("/ai/new", today);                                      // no hub in this installation: no entry point, no error
        Assert.DoesNotContain("Liegen geblieben", await BodyAsync(await k.Client.SendAsync(k.Get("/", w.Ben.Token))));

        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/ai/week/{entry}", w.Ben.Token, ("act", "drop"), ("next", "/"))).StatusCode);          // not Ben's line
        Assert.Equal("open", await k.SqlAsync("select state from item where id = $1", item));

        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/ai/week/{entry}", w.Anna.Token, ("act", "drop"), ("next", "/"))).StatusCode);
        Assert.Equal("dropped", await k.SqlAsync("select state from item where id = $1", item));
        var archived = await BodyAsync(await k.Client.SendAsync(k.Get("/", w.Anna.Token)));
        Assert.Contains("archiviert", archived);
        Assert.Contains("Zurückholen", archived);
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/ai/week/{entry}", w.Anna.Token, ("act", "restore"), ("next", "/"))).StatusCode);
        Assert.Equal("open", await k.SqlAsync("select state from item where id = $1", item));

        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/ai/week/{entry}", w.Anna.Token, ("act", "later"), ("next", "/"))).StatusCode);
        Assert.True((int)(await k.SqlAsync("select due_on - current_date from item where id = $1", item))! >= 6);
        Assert.Equal("later", await k.SqlAsync("select state from ai_week_entry where id = $1", entry));
        Assert.DoesNotContain("Liegen geblieben", await BodyAsync(await k.Client.SendAsync(k.Get("/", w.Anna.Token))));                         // nothing open on the card is left
        Assert.Equal(HttpStatusCode.Conflict, (await k.PostAsync($"/ai/week/{entry}", w.Anna.Token, ("act", "today"), ("next", "/"))).StatusCode);          // done with this line already
    }

    [Fact]
    public async Task An_item_only_shared_with_the_person_is_not_on_the_card_and_the_archive_act_cannot_drop_it_either()
    {
        var (w, _, entry) = await CardAsync();
        await using var _ = w;
        var k = w.Kit;
        var shared = Guid.NewGuid();
        await k.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Bens shared matter', current_date - 40)", shared, w.Ben.Id);
        await k.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", shared, w.Anna.Id);
        // a candidate: Anna sees it (shared) but may not remove it, so the card of a new week never names it
        await k.SqlAsync("delete from ai_week_card where user_id = $1", w.Anna.Id);                 // the lines go with it (cascade)
        w.Ai.Answers.Enqueue("""{"hints":[]}""");
        await k.App.Services.GetRequiredService<WeekCardRound>().RunAsync(DateTimeOffset.UtcNow, Ct);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from ai_week_entry where user_id = $1 and item_id = $2", w.Anna.Id, shared));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from ai_week_entry where user_id = $1", w.Anna.Id));
        // the act itself: a line that names the shared item (an older card) still cannot drop it
        var week = await k.SqlAsync("select week_start from ai_week_card where user_id = $1", w.Anna.Id);
        var stale = Guid.NewGuid();
        await k.SqlAsync("insert into ai_week_entry (id, user_id, week_start, item_id, reason, days, position) values ($1, $2, $3, $4, 'late', 40, 9)", stale, w.Anna.Id, week!, shared);
        Assert.Equal(HttpStatusCode.NotFound, (await k.PostAsync($"/ai/week/{stale}", w.Anna.Token, ("act", "drop"), ("next", "/"))).StatusCode);
        Assert.Equal("open", await k.SqlAsync("select state from item where id = $1", shared));
        Assert.Equal("open", await k.SqlAsync("select state from ai_week_entry where id = $1", stale));
    }

    [Fact]
    public async Task An_archived_line_stays_on_the_card_after_its_week_until_it_is_put_back()
    {
        var (w, item, entry) = await CardAsync();
        await using var _ = w;
        var k = w.Kit;
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/ai/week/{entry}", w.Anna.Token, ("act", "drop"), ("next", "/"))).StatusCode);
        await k.SqlAsync("insert into ai_week_card (user_id, week_start) select user_id, week_start - 14 from ai_week_card where user_id = $1", w.Anna.Id);
        await k.SqlAsync("update ai_week_entry set week_start = week_start - 14 where id = $1", entry);                // a week ago: the week is over
        Assert.Contains("Zurückholen", await BodyAsync(await k.Client.SendAsync(k.Get("/", w.Anna.Token))));
        Assert.Equal(HttpStatusCode.SeeOther, (await k.PostAsync($"/ai/week/{entry}", w.Anna.Token, ("act", "restore"), ("next", "/"))).StatusCode);
        Assert.Equal("open", await k.SqlAsync("select state from item where id = $1", item));
    }

    [Fact]
    public async Task A_failed_take_of_steps_keeps_every_posted_row_under_its_own_control()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = Guid.NewGuid();
        await k.SqlAsync("insert into item (id, title) values ($1, 'Paint the fence')", item);
        var r = await k.PostAsync($"/items/{item}/steps-ai", w.Anna.Token, ("step", "take"), ("title", "Paint the fence"),
            ("k1", "on"), ("t1", "First"), ("t2", ""), ("k3", "on"), ("t3", new string('x', 201)), ("k4", "on"), ("t4", "Last step"));          // row 2 emptied and unticked
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        var body = await BodyAsync(r);
        Assert.Contains("Last step", body);                                       // the last row is not cut
        Assert.Contains("name=\"t4\"", body);
        Assert.DoesNotContain("name=\"t2\"", body);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where parent_id = $1", item));
    }

    [Fact]
    public async Task A_wrong_field_on_taking_the_fill_shows_the_two_fields_again_with_what_was_posted()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        var item = Guid.NewGuid();
        await k.SqlAsync("insert into item (id, title) values ($1, 'Mow the lawn')", item);
        var r = await k.PostAsync($"/items/{item}/fill-ai", w.Anna.Token, ("step", "take"), ("needs_area", "1"), ("needs_minutes", "1"), ("minutes", "9999"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, r.StatusCode);
        var body = await BodyAsync(r);
        Assert.Contains("name=\"minutes\"", body);
        Assert.Contains("9999", body);
        Assert.Contains("name=\"area\"", body);
        Assert.DoesNotContain("name=\"step\" value=\"ask\"", body);          // not the ask card
    }

    [Fact]
    public async Task A_person_who_switched_the_card_off_gets_none_and_the_switches_are_their_own()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        await k.SqlAsync("insert into item (id, title, due_on) values ($1, 'Fix the shelf', current_date - 30)", Guid.NewGuid());
        var off = await k.PostAsync("/settings/ai-todo", w.Anna.Token, ("suggest", "1"));                       // weekly is not posted: off
        Assert.Equal(HttpStatusCode.SeeOther, off.StatusCode);
        Assert.Null(await k.SqlAsync("select 1 from person_ai where user_id = $1", w.Ben.Id));
        w.Ai.Answers.Enqueue("""{"hints":[]}""");
        await k.App.Services.GetRequiredService<WeekCardRound>().RunAsync(DateTimeOffset.UtcNow, Ct);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from ai_week_card where user_id = $1", w.Anna.Id));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from ai_week_card where user_id = $1", w.Ben.Id));
    }

    [Fact]
    public async Task Without_the_ai_the_round_makes_no_card_and_a_failed_call_still_makes_one_without_sentences_but_a_limit_waits()
    {
        await using var w = await StartAsync();
        var k = w.Kit;
        await k.SqlAsync("insert into item (id, title, due_on) values ($1, 'Fix the shelf', current_date - 30)", Guid.NewGuid());
        var round = k.App.Services.GetRequiredService<WeekCardRound>();
        w.Ai.Available = false;
        await round.RunAsync(DateTimeOffset.UtcNow, Ct);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from ai_week_card"));
        Assert.Empty(w.Ai.Asked);
        w.Ai.Available = true;
        w.Ai.Answers.Enqueue(AiCodes.LimitError());                                                  // Anna: the limit is reached, nothing went to the hub
        w.Ai.Answers.Enqueue(AiCodes.UnavailableError());                                            // Ben: the hub is away
        await round.RunAsync(DateTimeOffset.UtcNow, Ct);
        Assert.Equal(1L, await CountAsync(k, "select count(*) from ai_week_card"));                  // only Ben's: the card is there, its line without a sentence
        Assert.Equal(1L, await CountAsync(k, "select count(*) from ai_week_entry where hint is null"));
        w.Ai.Answers.Enqueue("""{"hints":[{"id":1,"hint":"Small first step."}]}""");
        await round.RunAsync(DateTimeOffset.UtcNow, Ct);
        Assert.Equal(2L, await CountAsync(k, "select count(*) from ai_week_card"));
    }
}
