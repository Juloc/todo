using Todo.Logic;

namespace Todo.Tests;

/// <summary>"Shall this become a routine?": which titles come back regularly, and what an answer changes.</summary>
public class RoutineTests
{
    private static readonly DateOnly Start = new(2026, 3, 2);

    private static Occurrence[] At(string title, params int[] days) => [.. days.Select(d => new Occurrence(Guid.CreateVersion7(), title, Start.AddDays(d), false))];

    [Theory]
    [InlineData(new[] { 0, 7, 14, 22 }, 1, "week")]
    [InlineData(new[] { 0, 14, 28 }, 2, "week")]
    [InlineData(new[] { 0, 31, 61, 92 }, 1, "month")]
    public void A_title_at_a_regular_distance_is_found(int[] days, int n, string unit)
    {
        var found = Assert.Single(Routines.Find(At("Müll rausbringen", days)));
        Assert.Equal((n, unit, Start.AddDays(days[^1])), (found.N, found.Unit, found.Last));
    }

    [Theory]
    [InlineData(new[] { 0, 7, 30 })]
    [InlineData(new[] { 0, 3, 6, 9 })]
    [InlineData(new[] { 0, 7 })]
    [InlineData(new[] { 0, 0, 7 })]
    public void Irregular_or_too_few_is_none(int[] days) => Assert.Empty(Routines.Find(At("Müll rausbringen", days)));

    [Fact]
    public void Two_titles_that_only_look_alike_are_none_and_case_and_spaces_are_no_difference()
    {
        Assert.Empty(Routines.Find([.. At("Müll rausbringen", 0, 7), .. At("Gelben Müll rausbringen", 14)]));
        Assert.Single(Routines.Find([.. At("Müll rausbringen", 0), .. At("müll  rausbringen ", 7), .. At("MÜLL RAUSBRINGEN", 14)]));
    }

    [Fact]
    public void A_routine_starts_on_the_next_day_of_its_rhythm()
    {
        Assert.Equal(Start.AddDays(21), Routines.Start(Start, 1, "week", Start.AddDays(16)));
        Assert.Equal(Start.AddDays(3), Routines.Start(Start.AddDays(3), 1, "week", Start));
        Assert.Equal(new DateOnly(2026, 3, 31), Routines.Start(new(2026, 1, 31), 1, "month", new(2026, 3, 5)));
    }

    // ---- through the pages

    private static async Task<(AppKit Kit, (Guid Id, string Token) Anna)> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        await kit.SqlAsync("insert into google_list (id, user_id, google_id, title, chosen) values ($1, $2, 'list-1', 'Tasks', true)", Guid.CreateVersion7(), anna.Id);
        return (kit, anna);
    }

    /// <summary>A task that came from Google, <paramref name="ago"/> days back; done unless <paramref name="open"/>.</summary>
    private static async Task<Guid> ImportedAsync(AppKit kit, Guid owner, string title, int ago, bool open = false)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on, state) values ($1, $2, $3, current_date - $4::int, $5)", id, owner, title, ago, open ? "open" : "done");
        await kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) select $1, $2, id, $3, '' from google_list", id, owner, id.ToString("N"));
        return id;
    }

    private static async Task<string> ListAsync(AppKit kit, string token) => await (await kit.Client.SendAsync(kit.Get("/?more=x", token))).Content.ReadAsStringAsync();

    private static string Cookies(HttpResponseMessage r) => Uri.UnescapeDataString(string.Join(";", r.Headers.TryGetValues("Set-Cookie", out var v) ? v : []));

    [Fact]
    public async Task The_list_asks_and_nothing_changes_without_a_yes_and_a_no_is_remembered()
    {
        var (kit, anna) = await StartAsync();
        await using var _ = kit;
        foreach (var ago in new[] { 15, 8 }) await ImportedAsync(kit, anna.Id, "Müll rausbringen", ago);
        var open = await ImportedAsync(kit, anna.Id, "Müll rausbringen", 1, open: true);

        Assert.Contains("action=\"/routines\"", await ListAsync(kit, anna.Token));
        Assert.Equal(0L, await kit.SqlAsync("select count(*) from item where rule_kind is not null or deleted_at is not null"));

        await kit.PostAsync("/routines", anna.Token, ("key", Routines.Key("Müll rausbringen")), ("answer", "no"));
        Assert.DoesNotContain("action=\"/routines\"", await ListAsync(kit, anna.Token));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and rule_kind is null and state = 'open'", open));
    }

    [Fact]
    public async Task A_yes_makes_one_routine_keeps_the_history_and_can_be_taken_back()
    {
        var (kit, anna) = await StartAsync();
        await using var _ = kit;
        await ImportedAsync(kit, anna.Id, "Müll rausbringen", 15);
        var older = await ImportedAsync(kit, anna.Id, "Müll rausbringen", 8, open: true);
        var newest = await ImportedAsync(kit, anna.Id, "Müll rausbringen", 1, open: true);

        var yes = await kit.PostAsync("/routines", anna.Token, ("key", Routines.Key("Müll rausbringen")), ("answer", "yes"));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and rule_kind = 'every' and rule_n = 1 and rule_unit = 'week' and starts_on >= current_date - 1 and due_on is null", newest));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is not null", older));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where state = 'done' and deleted_at is null"));

        var undo = System.Text.RegularExpressions.Regex.Match(Cookies(yes), @"/routines/undo\?[^""\\;|]+").Value;
        Assert.NotEmpty(undo);
        await kit.PostAsync(undo, anna.Token);
        Assert.Equal(2L, await kit.SqlAsync("select count(*) from item where rule_kind is null and state = 'open' and deleted_at is null and due_on is not null"));
    }

    [Fact]
    public async Task With_no_open_task_a_yes_makes_a_new_routine_and_none_of_them_asks_no_more()
    {
        var (kit, anna) = await StartAsync();
        await using var _ = kit;
        foreach (var ago in new[] { 15, 8, 1 }) await ImportedAsync(kit, anna.Id, "Blumen gießen", ago);
        foreach (var ago in new[] { 29, 15, 1 }) await ImportedAsync(kit, anna.Id, "Fenster putzen", ago);
        foreach (var ago in new[] { 64, 33, 2 }) await ImportedAsync(kit, anna.Id, "Miete prüfen", ago);

        await kit.PostAsync("/routines", anna.Token, ("key", Routines.Key("Blumen gießen")), ("answer", "yes"));
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where title = 'Blumen gießen' and rule_kind = 'every' and state = 'open'"));
        Assert.Contains("action=\"/routines\"", await ListAsync(kit, anna.Token));

        await kit.PostAsync("/routines", anna.Token, ("key", ""), ("answer", "none"));
        Assert.DoesNotContain("action=\"/routines\"", await ListAsync(kit, anna.Token));
        Assert.Equal(2L, await kit.SqlAsync("select count(*) from routine_no"));
    }
}
