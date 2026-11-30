using System.Net;
using System.Text.Json;
using Base.Data;

namespace Todo.Tests;

/// <summary>
/// Who sees and changes what (DATA-03, TEST-01): a person reaches only their own chores, completions and areas, in both directions, the administrator
/// included (the owner's rule, docs/ARCHITECTURE.md section 3); the id the page makes, and the version guard. Against a real PostgreSQL.
/// </summary>
public class OwnerTests
{
    private sealed record World(TestDb Db, TestApp App, Person Anna, Person Ben) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() { App.Dispose(); await Db.DisposeAsync(); }
    }

    /// <summary>Anna is the administrator (the first account), Ben a member.</summary>
    private static async Task<World> StartAsync()
    {
        var db = await TestDb.CreateAsync();
        var app = new TestApp(db);
        var anna = await TestPeople.AdminAsync(app, "anna");
        var ben = await TestPeople.MemberAsync(app, anna.Cookie.Split('=')[0], "ben");
        return new World(db, app, anna, ben);
    }

    private static object Chore(string name, string? area = null, int? version = null) =>
        new { name, areaId = area, kind = "after", n = 7, unit = "day", version };

    private static string Id(JsonElement e, string name = "id") => e.GetProperty(name).GetString()!;
    private static string NewId() => Guid.CreateVersion7().ToString();

    /// <summary>Anna's chore with one completion (a tap) and one area; the ids.</summary>
    private static async Task<(string Area, string Chore, string Completion, int Version)> AnnasAsync(World w)
    {
        var area = Id((await w.Anna.Post("/api/areas", new { name = "Bathroom", icon = "drop", cat = 4 })).Body);
        var chore = Id((await w.Anna.Post("/api/chores", Chore("Clean the bathroom", area))).Body);
        var tick = NewId();
        var done = await w.Anna.Post($"/api/chores/{chore}/done", new { id = tick });
        Assert.Equal(HttpStatusCode.OK, done.Status);
        return (area, chore, tick, done.Body.GetProperty("chore").GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Another_person_reaches_nothing_of_a_chore_its_history_or_its_area()
    {
        await using var w = await StartAsync();
        var (area, chore, completion, version) = await AnnasAsync(w);

        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Get($"/api/chores/{chore}")).Status);
        Assert.Empty((await w.Ben.Get($"/api/chores/{chore}/completions")).Body.GetProperty("items").EnumerateArray());
        Assert.Empty((await w.Ben.Get("/api/chores")).Body.GetProperty("items").EnumerateArray());
        Assert.Empty((await w.Ben.Get("/api/today")).Body.GetProperty("items").EnumerateArray());
        Assert.Empty((await w.Ben.Get("/api/areas")).Body.GetProperty("items").EnumerateArray());

        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Post($"/api/chores/{chore}/done", new { id = NewId() })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Post($"/api/chores/{chore}/done", new { id = NewId(), on = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3)) })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Put($"/api/chores/{chore}", Chore("Mine now", version: version))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Put($"/api/chores/{chore}/paused", new { paused = true })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Delete($"/api/chores/{chore}?version={version}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Delete($"/api/completions/{completion}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Put($"/api/areas/{area}", new { name = "Mine", icon = "home", cat = 0 })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Delete($"/api/areas/{area}")).Status);

        // nothing of Anna's changed
        var mine = (await w.Anna.Get($"/api/chores/{chore}")).Body;
        Assert.Equal("Clean the bathroom", mine.GetProperty("chore").GetProperty("name").GetString());
        Assert.Equal(1, mine.GetProperty("chore").GetProperty("total").GetInt32());
        Assert.False(mine.GetProperty("chore").GetProperty("paused").GetBoolean());
        Assert.Equal(1, await w.Db.Data.ScalarAsync<long>("select count(*) from area", CancellationToken.None));
    }

    [Fact]
    public async Task An_admin_sees_no_chore_or_completion_of_another_person()
    {
        await using var w = await StartAsync();
        var bens = Id((await w.Ben.Post("/api/chores", Chore("Feed the fish"))).Body);
        var tick = NewId();
        Assert.Equal(HttpStatusCode.OK, (await w.Ben.Post($"/api/chores/{bens}/done", new { id = tick })).Status);

        Assert.Equal(HttpStatusCode.NotFound, (await w.Anna.Get($"/api/chores/{bens}")).Status);
        Assert.Empty((await w.Anna.Get($"/api/chores/{bens}/completions")).Body.GetProperty("items").EnumerateArray());
        Assert.Empty((await w.Anna.Get("/api/chores")).Body.GetProperty("items").EnumerateArray());
        Assert.Empty((await w.Anna.Get("/api/today")).Body.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await w.Anna.Delete($"/api/completions/{tick}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Anna.Post($"/api/chores/{bens}/done", new { id = NewId() })).Status);
    }

    [Fact]
    public async Task A_chore_never_takes_an_area_of_another_person()
    {
        await using var w = await StartAsync();
        var bens = Id((await w.Ben.Post("/api/areas", new { name = "Garden", icon = "sun", cat = 2 })).Body);
        var made = await w.Anna.Post("/api/chores", Chore("Mow the lawn", bens));
        Assert.Equal(HttpStatusCode.BadRequest, made.Status);
        Assert.Equal("invalid", made.Body.GetProperty("fields").GetProperty("areaId").GetString());
        // and the database refuses it too, whatever the code does (the key names the owner)
        var chore = Id((await w.Anna.Post("/api/chores", Chore("Mow the lawn"))).Body);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            w.Db.Data.ExecAsync("update chore set area_id = $1 where id = $2", CancellationToken.None, Guid.Parse(bens), Guid.Parse(chore)));
    }

    [Fact]
    public async Task The_id_of_the_page_makes_one_completion_and_is_never_taken_from_another_chore()
    {
        await using var w = await StartAsync();
        var (_, chore, completion, _) = await AnnasAsync(w);

        // the same request again (a retry, a second tap): the same completion, nothing new
        var again = await w.Anna.Post($"/api/chores/{chore}/done", new { id = completion });
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(completion, Id(again.Body, "completion"));
        Assert.Equal(1, again.Body.GetProperty("chore").GetProperty("total").GetInt32());

        // the id of that completion on another chore, of Anna's or of Ben's: refused
        var other = Id((await w.Anna.Post("/api/chores", Chore("Water the plants"))).Body);
        var taken = await w.Anna.Post($"/api/chores/{other}/done", new { id = completion });
        Assert.Equal(HttpStatusCode.Conflict, taken.Status);
        Assert.Equal("completion.taken", Id(taken.Body, "error"));
        // on another person's chore the same id is "not found": the answer tells nothing about Anna's rows
        var bens = Id((await w.Ben.Post("/api/chores", Chore("Feed the fish"))).Body);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Post($"/api/chores/{bens}/done", new { id = completion })).Status);
        Assert.Equal(1, await w.Db.Data.ScalarAsync<long>("select count(*) from completion", CancellationToken.None));

        // a tick needs the id
        var none = await w.Anna.Post($"/api/chores/{chore}/done", new { });
        Assert.Equal("required", none.Body.GetProperty("fields").GetProperty("id").GetString());
    }

    [Fact]
    public async Task Edit_and_delete_of_an_older_version_are_refused()
    {
        await using var w = await StartAsync();
        var (_, chore, _, version) = await AnnasAsync(w);

        var stale = await w.Anna.Put($"/api/chores/{chore}", Chore("Clean the bath", version: version - 1));
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Equal("chore.changed", Id(stale.Body, "error"));
        Assert.Equal(HttpStatusCode.Conflict, (await w.Anna.Delete($"/api/chores/{chore}?version={version - 1}")).Status);

        var edited = await w.Anna.Put($"/api/chores/{chore}", Chore("Clean the bath", version: version));
        Assert.Equal(HttpStatusCode.OK, edited.Status);
        var now = edited.Body.GetProperty("version").GetInt32();
        Assert.Equal(version + 1, now);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Anna.Put($"/api/chores/{chore}", Chore("Again", version: version))).Status);   // the version just used is old now
        Assert.Equal(HttpStatusCode.NoContent, (await w.Anna.Delete($"/api/chores/{chore}?version={now}")).Status);
        Assert.Equal(0, await w.Db.Data.ScalarAsync<long>("select count(*) from completion", CancellationToken.None));            // the history went with it
    }

    [Fact]
    public async Task The_undo_of_a_removal_puts_back_the_same_row_for_its_owner_within_ten_minutes()
    {
        await using var w = await StartAsync();
        var (_, chore, completion, _) = await AnnasAsync(w);
        var before = (await w.Anna.Get($"/api/chores/{chore}")).Body.GetProperty("completions")[0];

        Assert.Equal(HttpStatusCode.NoContent, (await w.Anna.Delete($"/api/completions/{completion}")).Status);
        Assert.Equal(0, (await w.Anna.Get($"/api/chores/{chore}")).Body.GetProperty("chore").GetProperty("total").GetInt32());

        Assert.Equal(HttpStatusCode.NotFound, (await w.Ben.Post($"/api/completions/{completion}/restore")).Status);       // not his
        Assert.Equal(HttpStatusCode.NoContent, (await w.Anna.Post($"/api/completions/{completion}/restore")).Status);
        Assert.Equal(before.ToString(), (await w.Anna.Get($"/api/chores/{chore}")).Body.GetProperty("completions")[0].ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await w.Anna.Post($"/api/completions/{completion}/restore")).Status);     // once

        // after the window it is gone for good
        Assert.Equal(HttpStatusCode.NoContent, (await w.Anna.Delete($"/api/completions/{completion}")).Status);
        await w.Db.Data.ExecAsync("update completion_trash set removed_at = removed_at - interval '11 minutes'", CancellationToken.None);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Anna.Post($"/api/completions/{completion}/restore")).Status);
        Assert.Equal(0, await w.Db.Data.ScalarAsync<long>("select count(*) from completion_trash", CancellationToken.None));
    }

    [Fact]
    public async Task Deleting_the_person_who_did_it_leaves_the_history_of_the_chore()
    {
        await using var w = await StartAsync();
        var (_, chore, _, _) = await AnnasAsync(w);
        // milestone 2 lets Ben tick off Anna's shared chore; here his completion is written directly
        await w.Db.Data.ExecAsync("insert into completion (id, chore_id, user_id, done_on, done_at, source) values ($1, $2, $3, current_date, now(), 'tap')",
            CancellationToken.None, Guid.CreateVersion7(), Guid.Parse(chore), w.Ben.Id);
        await w.Db.Data.ExecAsync("delete from users where id = $1", CancellationToken.None, w.Ben.Id);
        Assert.Equal(2, (await w.Anna.Get($"/api/chores/{chore}")).Body.GetProperty("chore").GetProperty("total").GetInt32());
    }
}

/// <summary>The settled day of a completion entered afterwards (docs/ARCHITECTURE.md, section 4), through the API against PostgreSQL.</summary>
public class SettledDayTests
{
    [Fact]
    public async Task An_entry_before_the_first_day_settles_nothing_and_a_late_one_keeps_the_rhythm()
    {
        await using var db = await TestDb.CreateAsync();
        using var app = new TestApp(db);
        var anna = await TestPeople.AdminAsync(app, "anna");
        var today = DateOnly.Parse((await anna.Get("/api/today")).Body.GetProperty("today").GetString()!);
        var made = await anna.Post("/api/chores", new { name = "Water the plants", kind = "every", n = 7, unit = "day", startsOn = today });
        var chore = made.Body.GetProperty("id").GetString();

        // done four days before the chore existed: it stays due today
        var early = await anna.Post($"/api/chores/{chore}/done", new { id = Guid.CreateVersion7(), on = today.AddDays(-4) });
        Assert.Equal(today.ToString("yyyy-MM-dd"), early.Body.GetProperty("chore").GetProperty("due").GetString());
        // ticked today: next week
        var tick = await anna.Post($"/api/chores/{chore}/done", new { id = Guid.CreateVersion7() });
        Assert.Equal(today.AddDays(7).ToString("yyyy-MM-dd"), tick.Body.GetProperty("chore").GetProperty("due").GetString());
    }
}

