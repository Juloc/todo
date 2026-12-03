using System.Text.Json;
using Todo.Google;

namespace Todo.Tests;

/// <summary>The pure parts of the Google sync (docs/GOOGLE-SYNC.md): the fingerprint, who wins a conflict, the shape of a task, the text from outside, PKCE, the back-off, and the two rules of the sources.</summary>
public class GoogleLogicTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_fingerprint_changes_with_every_synced_field_and_with_nothing_else()
    {
        var a = new SyncFields("Milk", "2 litres", new DateOnly(2026, 12, 5), false);
        Assert.Equal(a.Fingerprint(), new SyncFields("Milk", "2 litres", new DateOnly(2026, 12, 5), false).Fingerprint());
        Assert.NotEqual(a.Fingerprint(), (a with { Title = "Milk " }).Fingerprint());
        Assert.NotEqual(a.Fingerprint(), (a with { Note = "" }).Fingerprint());
        Assert.NotEqual(a.Fingerprint(), (a with { Due = null }).Fingerprint());
        Assert.NotEqual(a.Fingerprint(), (a with { Done = true }).Fingerprint());
        // the length of each part is in the text, so moving a character between title and note changes it
        Assert.NotEqual(new SyncFields("ab", "c", null, false).Fingerprint(), new SyncFields("a", "bc", null, false).Fingerprint());
    }

    [Fact]
    public void Who_wins_a_conflict_by_updated_time()
    {
        var agreed = new SyncFields("A", "", null, false);
        var changed = agreed with { Title = "B" };
        var other = agreed with { Title = "C" };
        var h = agreed.Fingerprint();
        Assert.Equal((Winner.Nobody, false), Conflicts.Decide(h, agreed, agreed, T0, T0));
        Assert.Equal((Winner.Google, false), Conflicts.Decide(h, changed, agreed, T0, T0.AddHours(5)));         // only Google changed: it wins whatever the clocks say
        Assert.Equal((Winner.Todo, false), Conflicts.Decide(h, agreed, changed, T0.AddHours(5), T0));
        Assert.Equal((Winner.Google, true), Conflicts.Decide(h, changed, other, T0.AddMinutes(1), T0));         // both changed: the newer wins
        Assert.Equal((Winner.Todo, true), Conflicts.Decide(h, changed, other, T0, T0.AddMinutes(1)));
        Assert.Equal((Winner.Todo, true), Conflicts.Decide(h, changed, other, T0, T0));                          // equal: Todo
        Assert.Equal((Winner.Google, false), Conflicts.Decide(h, changed, changed, T0, T0));                     // both changed to the same thing: nothing to fight about
    }

    [Theory]
    [InlineData("2026-12-05T00:00:00.000Z", 2026, 12, 5)]
    [InlineData("2026-12-05T23:30:00+14:00", 2026, 12, 5)]       // only the date counts, never moved by a zone
    [InlineData("2026-12-05", 2026, 12, 5)]
    public void The_due_day_is_the_date_only(string text, int y, int m, int d) => Assert.Equal(new DateOnly(y, m, d), TaskJson.ParseDue(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tomorrow")]
    [InlineData("1999-01-01T00:00:00.000Z")]
    [InlineData("2200-01-01T00:00:00.000Z")]
    public void An_unreadable_or_absurd_due_day_is_none(string? text) => Assert.Null(TaskJson.ParseDue(text));

    [Fact]
    public void Text_from_google_loses_control_and_bidi_characters_and_is_cut_by_whole_characters()
    {
        Assert.Equal("ab", GoogleText.Clean("a\u0000b\u202E", 50));              // NUL and a right-to-left override
        Assert.Equal("a b", GoogleText.Clean("a\u2028 b", 50).Replace("  ", " "));
        var emoji = string.Concat(Enumerable.Repeat("\U0001F600", 10));
        Assert.Equal(string.Concat(Enumerable.Repeat("\U0001F600", 3)), GoogleText.Clean(emoji, 3));     // never half a surrogate pair
        Assert.Equal("one\ntwo", GoogleText.Clean("one\r\ntwo", 50, multiline: true));
        Assert.Equal("onetwo", GoogleText.Clean("one\ntwo", 50));
        Assert.Equal(200, GoogleText.Clean(new string('x', 5000), 200).Length);
    }

    [Fact]
    public void A_patch_clears_a_removed_day_and_a_completion_and_a_done_task_carries_no_completed_time()
    {
        var open = TaskJson.Body(new SyncFields("T", "", null, false));
        Assert.Equal("needsAction", open["status"]!.GetValue<string>());
        Assert.True(open.ContainsKey("due") && open["due"] is null);
        Assert.True(open.ContainsKey("completed") && open["completed"] is null);
        var done = TaskJson.Body(new SyncFields("T", "n", new DateOnly(2026, 12, 5), true));
        Assert.Equal("completed", done["status"]!.GetValue<string>());
        Assert.Equal("2026-12-05T00:00:00.000Z", done["due"]!.GetValue<string>());
        Assert.False(done.ContainsKey("completed"));
    }

    [Fact]
    public void A_task_that_cannot_be_read_is_skipped_not_fatal()
    {
        static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;
        Assert.Null(TaskJson.TryParse(J("{}")));
        Assert.Null(TaskJson.TryParse(J("""{"id":"x"}""")));                                   // no updated time
        Assert.Null(TaskJson.TryParse(J("""{"id":"x","updated":"not a time"}""")));
        Assert.Null(TaskJson.TryParse(J("[]")));
        Assert.Null(TaskJson.TryParse(J($$"""{"id":"{{new string('i', 400)}}","updated":"2026-12-03T10:00:00.000Z"}""")));
        var ok = TaskJson.TryParse(J("""{"id":"x","title":"  Milk\u0000 ","status":"completed","due":"2026-12-05T00:00:00.000Z","updated":"2026-12-03T10:00:00.000Z","parent":"p"}"""))!;
        Assert.Equal("Milk", ok.Title);
        Assert.True(ok.Completed);
        Assert.Equal("p", ok.ParentId);
    }

    [Fact]
    public void Only_the_tasks_scope_alone_is_accepted()
    {
        Assert.True(GoogleScopes.IsExactlyTasks(GoogleScopes.Tasks));
        Assert.False(GoogleScopes.IsExactlyTasks(""));
        Assert.False(GoogleScopes.IsExactlyTasks("https://www.googleapis.com/auth/tasks.readonly"));
        Assert.False(GoogleScopes.IsExactlyTasks(GoogleScopes.Tasks + " https://www.googleapis.com/auth/calendar"));
    }

    [Fact]
    public void Pkce_S256_matches_the_example_of_RFC_7636() =>
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public void The_authorization_address_asks_for_one_scope_PKCE_and_no_granted_extras()
    {
        var client = new GoogleClient(new HttpClient(), GoogleUrls.Real);
        var url = client.AuthorizeUrl("client-id", "https://example.com/google/callback", "state1", "verifier1");
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", url);
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
        Assert.Equal(GoogleScopes.Tasks, q["scope"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal(Pkce.Challenge("verifier1"), q["code_challenge"]);
        Assert.Equal("false", q["include_granted_scopes"]);
        Assert.Equal("offline", q["access_type"]);
    }

    [Fact]
    public void The_back_off_doubles_from_a_minute_and_stops_at_an_hour()
    {
        static double Seconds(int failures) => Backoff.After(failures, new Random(1)).TotalSeconds;
        Assert.InRange(Seconds(1), 60, 66);
        Assert.InRange(Seconds(2), 120, 126);
        Assert.InRange(Seconds(3), 240, 246);
        Assert.InRange(Seconds(7), 3600, 3606);
        Assert.InRange(Seconds(50), 3600, 3606);
    }

    [Fact]
    public void A_chore_is_never_done_for_google_and_a_one_off_is_done_when_it_is()
    {
        Assert.False(ItemFields.Of("T", "", isChore: true, new DateOnly(2026, 12, 5), "done").Done);
        Assert.True(ItemFields.Of("T", "", isChore: false, null, "done").Done);
        Assert.False(ItemFields.Of("T", "", isChore: false, null, "open").Done);
    }

    // ---- two rules of the sources ----

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Todo.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    [Fact]
    public void Nothing_but_the_writer_sends_a_task_write_and_nothing_but_Integrations_holds_an_HttpClient()
    {
        var src = Path.Combine(Root(), "src", "Todo");
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")))
        {
            var name = Path.GetFileName(file);
            var text = File.ReadAllText(file);
            if (name is not ("GoogleClient.cs" or "GoogleWriter.cs"))
                foreach (var call in new[] { ".InsertTask(", ".PatchTask(", ".DeleteTask(" })
                    Assert.False(text.Contains(call), $"{name} writes to Google; only GoogleWriter may ({call}).");
            if (!file.Contains("/Integrations/"))
                Assert.False(text.Contains("new HttpClient(") || text.Contains("IHttpClientFactory"), $"{name} holds an HttpClient outside Integrations/.");
        }
    }

    [Fact]
    public void The_production_files_never_mention_the_stand_in()
    {
        foreach (var path in new[] { "docker-compose.yml", "Dockerfile", Path.Combine("deploy", "stack", "docker-compose.yml") })
        {
            var full = Path.Combine(Root(), path);
            if (!File.Exists(full)) continue;
            var text = File.ReadAllText(full);
            Assert.DoesNotContain("STANDIN", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Development", text, StringComparison.Ordinal);
        }
        Assert.True(File.Exists(Path.Combine(Root(), "docker-compose.yml")));
    }

    [Fact]
    public void A_real_client_is_refused_while_the_stand_in_is_on_and_a_stand_in_client_otherwise()
    {
        Assert.True(new GoogleStandInGuard(true).Refuses("123-real.apps.googleusercontent.com"));
        Assert.False(new GoogleStandInGuard(true).Refuses("standin-client"));
        Assert.False(new GoogleStandInGuard(false).Refuses("123-real.apps.googleusercontent.com"));
    }
}
