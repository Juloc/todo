using System.Net;
using System.Text.RegularExpressions;

namespace Todo.Tests;

/// <summary>What a repeat of Google's own may never do to the person's tasks (docs/GOOGLE-SYNC.md): read through the list's own page, answered through its own form.</summary>
public class GoogleSeriesProofTests
{
    private const string Acc = "anna@example.com";
    internal static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    internal static string Day(int from) => Today.AddDays(from).ToString("yyyy-MM-dd") + "T00:00:00.000Z";

    internal static async Task<(GoogleWorld W, StandList List, Guid Area)> LinkedAsync()
    {
        var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Home")).Ok);
        var area = await w.LinkAsync(w.Anna, "Home");
        return (w, w.ListOf(Acc, "Home"), area);
    }

    internal static void Tick(GoogleWorld w, StandTask t) { t.Status = "completed"; t.Completed = w.Stand.Now(); w.Stand.Touch(t); }

    private static async Task<(GoogleWorld W, StandList List, StandTask Open)> AskedAsync(string openNote = "")
    {
        var (w, list, _) = await LinkedAsync();
        w.Stand.Add(list, "Bins", due: Day(-14), completed: true);
        w.Stand.Add(list, "Bins", due: Day(-7), completed: true);
        var open = w.Stand.Add(list, "Bins", due: Day(0), notes: openNote);
        await w.RunSyncAsync(w.Anna.Id);
        return (w, list, open);
    }

    /// <summary>The hidden fields of the question (or of the answered note) on the list, as the browser would send them; null: none.</summary>
    internal static async Task<(string, string)[]?> FormAsync(GoogleWorld w, string button)
    {
        var response = await w.Kit.Client.SendAsync(w.Kit.Get("/items", w.Anna.Token), TestContext.Current.CancellationToken);
        while (response.Headers.Location is { } to) response = await w.Kit.Client.SendAsync(w.Kit.Get(to.ToString(), w.Anna.Token), TestContext.Current.CancellationToken);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var form = Regex.Matches(html, "<form[^>]*action=\"/series\".*?</form>", RegexOptions.Singleline).Select(m => m.Value).FirstOrDefault(f => f.Contains("value=\"" + button + "\""));
        if (form is null) { TestContext.Current.TestOutputHelper!.WriteLine($"FORM {(int)response.StatusCode} {html.Length} " + (html.IndexOf("/series", StringComparison.Ordinal) is var at and >= 0 ? html.Substring(Math.Max(0, at - 300), 700) : "none")); return null; }
        return [.. Regex.Matches(form, "<input type=\"hidden\" name=\"(next|list|key|items)\" value=\"([^\"]*)\"").Select(m => (m.Groups[1].Value, m.Groups[2].Value)), ("answer", button)];
    }

    internal static async Task AnswerAsync(GoogleWorld w, string answer)
    {
        var fields = await FormAsync(w, answer);
        Assert.NotNull(fields);
        var response = await w.Kit.PostAsync("/series", w.Anna.Token, fields);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
    }

    private static async Task SyncAsync(GoogleWorld w) { await w.RunSyncAsync(w.Anna.Id); await w.RunSyncAsync(w.Anna.Id); }

    private static Task<object?> SqlAsync(GoogleWorld w, string sql, params object?[] args) => w.Kit.SqlAsync(sql, args);

    [Fact]
    public async Task F1_a_chore_made_here_behaves_as_ever_after_its_window_is_saved()
    {
        var (w, list, area) = await LinkedAsync();
        await using var _ = w;
        var chore = await w.ChoreAsync(w.Anna.Id, area, "Water");
        await SyncAsync(w);
        var task = Assert.Single(list.Tasks);
        var version = (int)(await SqlAsync(w, "select version from item where id = $1", chore))!;
        var saved = await w.Kit.PostAsync($"/items/{chore}/window", w.Anna.Token, ("version", version.ToString()), ("title", "Water"), ("kind", "task"), ("repeat", "own"), ("n", "1"), ("unit", "day"), ("area", area.ToString()), ("who", "mine"), ("who0", "mine"), ("priority", "2"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.PostAsync($"/items/{chore}/done", w.Anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/items"))).StatusCode);
        await SyncAsync(w);
        Assert.Equal("needsAction", task.Status);
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from google_link where item_id = $1", chore));
    }

    [Fact]
    public async Task F2_taking_the_next_task_sends_nothing_googles_note_wins_ours_is_kept_and_no_date_stays_no_date()
    {
        var (w, list, open) = await AskedAsync("ours");
        await using var _ = w;
        await AnswerAsync(w, "yes");
        Tick(w, open);
        await SyncAsync(w);
        var writes = w.Stand.Writes();
        var next = w.Stand.Add(list, "Bins", due: Day(7), notes: "theirs");
        await SyncAsync(w);
        Assert.Equal(("theirs", Day(7)), (next.Notes, next.Due));
        Assert.Equal(writes, w.Stand.Writes());
        Assert.Equal("theirs", await SqlAsync(w, "select note from item where rule_kind is not null"));
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from item_kept_text where note = 'ours'"));
        Tick(w, next);
        await SyncAsync(w);
        var dateless = w.Stand.Add(list, "Bins");
        await SyncAsync(w);
        Assert.Null(dateless.Due);
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from item where title = 'Bins' and state = 'open' and rule_kind is null and due_on is null"));
    }

    [Fact]
    public async Task F3_an_item_that_is_no_longer_private_in_the_list_takes_nothing()
    {
        var (w, list, open) = await AskedAsync();
        await using var _ = w;
        await AnswerAsync(w, "yes");
        Tick(w, open);
        await SyncAsync(w);
        await SqlAsync(w, "update item set owner_id = null, area_id = null where rule_kind is not null");
        w.Stand.Add(list, "Bins", due: Day(7));
        await SyncAsync(w);
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from item where title = 'Bins' and rule_kind is null and state = 'open' and owner_id is not null"));
        Assert.Equal(0L, await SqlAsync(w, "select count(*) from google_link l join item i on i.id = l.item_id where i.owner_id is null"));
    }

    [Fact]
    public async Task F4_undo_puts_back_what_was_and_a_task_linked_since_is_an_item_of_its_own()
    {
        var (w, list, open) = await AskedAsync("ours");
        await using var _ = w;
        const string Print = "select string_agg(concat_ws('|', i.id, i.title, i.note, i.state, i.due_on, i.rule_kind, l.google_id, l.closed_at is null), ',' order by i.id) from item i left join google_link l on l.item_id = i.id";
        var before = (string)(await SqlAsync(w, Print))!;
        await AnswerAsync(w, "yes");
        await AnswerAsync(w, "undo");
        Assert.Equal(before, await SqlAsync(w, Print));

        await AnswerAsync(w, "yes");
        Tick(w, open);
        await SyncAsync(w);
        var next = w.Stand.Add(list, "Bins", due: Day(7), notes: "theirs");
        await SyncAsync(w);
        var writes = w.Stand.Writes();
        await AnswerAsync(w, "undo");
        await SyncAsync(w);
        Assert.Equal(writes, w.Stand.Writes());
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from google_link l join item i on i.id = l.item_id where l.google_id = $1 and i.rule_kind is null and i.state = 'open' and i.note = 'theirs'", next.Id));
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from item where state = 'done' and title = 'Bins' and note = 'ours'") as long? ?? 0);
        Assert.Equal(0L, await SqlAsync(w, "select count(*) from item where rule_kind is not null"));
    }

    [Fact]
    public async Task F5_a_yes_for_what_has_changed_since_changes_nothing_and_asks_anew()
    {
        var (w, _, _) = await AskedAsync();
        await using var __ = w;
        var shown = await FormAsync(w, "yes");
        await SqlAsync(w, "update item set title = 'Something else' where id = (select id from item where state = 'done' order by due_on limit 1)");
        var response = await w.Kit.PostAsync("/series", w.Anna.Token, shown!);
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal(0L, await SqlAsync(w, "select count(*) from item where rule_kind is not null"));
        Assert.Equal(3L, await SqlAsync(w, "select count(*) from item where state <> 'dropped'"));
    }

    [Fact]
    public async Task F6_a_task_of_the_same_title_far_from_the_expected_day_is_no_part_of_it()
    {
        var (w, list, _) = await LinkedAsync();
        await using var __ = w;
        var far = w.Stand.Add(list, "Bins", due: Day(-200), completed: true);
        w.Stand.Add(list, "Bins", due: Day(-14), completed: true);
        w.Stand.Add(list, "Bins", due: Day(-7), completed: true);
        var open = w.Stand.Add(list, "Bins", due: Day(0));
        await SyncAsync(w);
        await AnswerAsync(w, "yes");
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from item i join google_link l on l.item_id = i.id where l.google_id = $1 and i.state = 'done' and i.rule_kind is null", far.Id));
        Tick(w, open);
        await SyncAsync(w);
        var other = w.Stand.Add(list, "Bins", due: Day(40));
        await SyncAsync(w);
        Assert.Equal(1L, await SqlAsync(w, "select count(*) from item i join google_link l on l.item_id = i.id where l.google_id = $1 and i.rule_kind is null", other.Id));
    }

    [Fact]
    public async Task F7_yes_never_moves_the_task_that_is_open_at_google()
    {
        var (w, _, open) = await AskedAsync();
        await using var __ = w;
        var writes = w.Stand.Writes();
        await AnswerAsync(w, "yes");
        w.Stand.Touch(open);
        await SyncAsync(w);
        Assert.Equal(Day(0), open.Due);
        Assert.Equal("needsAction", open.Status);
        Assert.Equal(writes, w.Stand.Writes());
        var page = await (await w.Kit.Client.SendAsync(w.Kit.Get("/items", w.Anna.Token), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Seite nicht gefunden", page);
    }
}
