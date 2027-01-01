using Todo.Google;
using Todo.Services;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>Repeats of Google's own (docs/GOOGLE-SYNC.md): recognised by title, list and distance, asked once, and then one item; no task lost, none doubled, whatever Google does with the id and the completed one.</summary>
public class GoogleSeriesTests
{
    private const string Acc = "anna@example.com";
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);
    private static string Day(int from) => Today.AddDays(from).ToString("yyyy-MM-dd") + "T00:00:00.000Z";

    private static async Task<(GoogleWorld W, StandList List)> LinkedAsync()
    {
        var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Home")).Ok);
        await w.LinkAsync(w.Anna, "Home");
        return (w, w.ListOf(Acc, "Home"));
    }

    private static void Tick(GoogleWorld w, StandTask t) { t.Status = "completed"; t.Completed = w.Stand.Now(); w.Stand.Touch(t); }

    /// <summary>Two done a week apart and the one open today.</summary>
    private static async Task<(GoogleWorld W, StandList List, StandTask Open)> AskedAsync()
    {
        var (w, list) = await LinkedAsync();
        w.Stand.Add(list, "Bins", due: Day(-14), completed: true);
        w.Stand.Add(list, "bins ", due: Day(-7), completed: true);
        var open = w.Stand.Add(list, "Bins", due: Day(0));
        await w.RunSyncAsync(w.Anna.Id);
        return (w, list, open);
    }

    private static Task<TidyState> StateAsync(GoogleWorld w) => w.RunAsync(w.Anna.Token, w.Svc<ReadTidyState>(), new Base.Service.None()).ContinueWith(t => t.Result.Value);

    private static async Task<SeriesAsk> AnswerAsync(GoogleWorld w, string answer)
    {
        var ask = Assert.Single((await StateAsync(w)).Series);
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<AnswerSeries>(), new SeriesAnswer(ask.List, ask.Key, answer))).Ok);
        return ask;
    }

    private static Task<long> OpenAsync(GoogleWorld w) => w.CountAsync("select count(*) from item where state = 'open'");

    private static Task<long> DoneAsync(GoogleWorld w) => w.CountAsync("select count(*) from completion");

    [Fact]
    public async Task A_steady_series_is_asked_once_and_yes_makes_one_item_with_the_history_and_writes_nothing()
    {
        var (w, _, _) = await AskedAsync();
        await using var __ = w;
        var ask = Assert.Single((await StateAsync(w)).Series);
        Assert.Equal((1, "week", (string?)null), (ask.N, ask.Unit, ask.Answer));
        await AnswerAsync(w, "yes");
        await w.RunSyncAsync(w.Anna.Id);

        Assert.Equal(1, await OpenAsync(w));
        Assert.Equal(1, await w.CountAsync("select count(*) from item where rule_kind = 'every' and rule_unit = 'week' and state = 'open'"));
        Assert.Equal(2, await w.CountAsync("select count(*) from completion k join item i on i.id = k.item_id where i.rule_kind is not null"));
        // at most the open task is written with what it already says; nothing is made or deleted
        Assert.DoesNotContain(w.Stand.Calls, c => c.Method is "POST" or "DELETE" && c.Path.Contains("/tasks"));
    }

    [Theory]
    [InlineData("stays", false)]
    [InlineData("hidden", false)]
    [InlineData("deleted", false)]
    [InlineData("stays", true)]
    public async Task Ticked_at_google_the_next_is_the_same_item_whatever_becomes_of_the_old_and_its_id(string old, bool sameId)
    {
        var (w, list, open) = await AskedAsync();
        await using var _ = w;
        await AnswerAsync(w, "yes");
        Tick(w, open);
        open.Hidden = old == "hidden";
        open.Deleted = old == "deleted";
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await OpenAsync(w));
        var expected = old == "deleted" ? 2 : 3;
        // a task that is deleted and not completed is only gone; completed and deleted counts as done
        Assert.Equal(old == "deleted" ? 3 : expected, await DoneAsync(w));

        if (sameId) { open.Status = "needsAction"; open.Completed = null; open.Due = Day(7); w.Stand.Touch(open); }
        else w.Stand.Add(list, "Bins", due: Day(7));
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);

        Assert.Equal(1, await OpenAsync(w));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_link where closed_at is null"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_log where detail = $1", sameId ? "google-repeat: same id" : "google-repeat: new id"));
        Assert.Equal(0, w.Stand.Writes());
    }

    [Fact]
    public async Task A_tick_here_completes_the_task_at_google_and_sends_no_second_one()
    {
        var (w, list, open) = await AskedAsync();
        await using var _ = w;
        await AnswerAsync(w, "yes");
        var item = (Guid)(await w.Kit.SqlAsync("select id from item where state = 'open'"))!;
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<Complete>(), new CompleteInput(item, Guid.CreateVersion7(), null))).Ok);
        await w.RunSyncAsync(w.Anna.Id);
        await w.RunSyncAsync(w.Anna.Id);

        Assert.Equal("completed", open.Status);
        Assert.Equal(3, list.Tasks.Count);
        Assert.Equal(1, await OpenAsync(w));
        Assert.Equal(3, await DoneAsync(w));

        w.Stand.Add(list, "Bins", due: Day(7));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await OpenAsync(w));
        Assert.Equal(4, list.Tasks.Count);
        Assert.Equal(3, await DoneAsync(w));
    }

    [Fact]
    public async Task No_is_never_asked_again_and_undo_puts_back_what_was()
    {
        var (w, list, _) = await AskedAsync();
        await using var __ = w;
        var before = (string)(await w.Kit.SqlAsync("select string_agg(id::text || state || coalesce(due_on::text, '') || coalesce(rule_kind, ''), ',' order by id) from item"))!;
        await AnswerAsync(w, "yes");
        await AnswerAsync(w, "undo");
        Assert.Equal(before, await w.Kit.SqlAsync("select string_agg(id::text || state || coalesce(due_on::text, '') || coalesce(rule_kind, ''), ',' order by id) from item"));
        Assert.Equal(2, await w.CountAsync("select count(distinct item_id) from completion"));
        Assert.Equal(3, await w.CountAsync("select count(*) from google_link where closed_at is null"));

        await AnswerAsync(w, "no");
        w.Stand.Add(list, "Bins", due: Day(7));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("no", Assert.Single((await StateAsync(w)).Series).Answer);
        Assert.Equal(0, w.Stand.Writes());
    }

    [Fact]
    public async Task Two_open_at_once_or_an_unsteady_distance_are_no_series()
    {
        var (w, list) = await LinkedAsync();
        await using var _ = w;
        w.Stand.Add(list, "Bins", due: Day(-14), completed: true);
        w.Stand.Add(list, "Bins", due: Day(-7), completed: true);
        w.Stand.Add(list, "Bins", due: Day(0));
        w.Stand.Add(list, "Bins", due: Day(7));
        w.Stand.Add(list, "Gym", due: Day(-20), completed: true);
        w.Stand.Add(list, "Gym", due: Day(-14), completed: true);
        w.Stand.Add(list, "Gym", due: Day(-1), completed: true);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Empty((await StateAsync(w)).Series);
    }

    [Fact]
    public void Times_of_day_that_differ_are_two_things_and_a_day_of_the_month_is_monthly()
    {
        var day = new DateOnly(2027, 1, 5);
        Assert.Null(Series.Of([new(day, new(8, 0), true), new(day.AddDays(7), new(20, 0), true), new(day.AddDays(14), new(8, 0), true)]));
        Assert.Equal(new Series.Found(1, "month", new(2027, 4, 5)), Series.Of([new(day, null, true), new(day.AddMonths(1), null, true), new(day.AddMonths(2), null, true)]));
    }

    [Fact]
    public async Task A_repeat_set_by_hand_on_a_task_from_google_is_the_same_series()
    {
        var (w, list) = await LinkedAsync();
        await using var _ = w;
        w.Stand.Add(list, "Plants", due: Day(0));
        await w.RunSyncAsync(w.Anna.Id);
        var item = (Guid)(await w.Kit.SqlAsync("select id from item"))!;
        await w.Kit.SqlAsync("update item set rule_kind = 'every', rule_n = 1, rule_unit = 'week', rule_days = 0, starts_on = due_on, due_on = null where id = $1", item);
        Assert.True((await w.RunAsync(w.Anna.Token, w.Svc<MarkSeries>(), item)).Value);
        w.Stand.Add(list, "Plants", due: Day(7), completed: false);
        await w.RunSyncAsync(w.Anna.Id);
        // the first is still open at Google, so the second is a task of its own: nothing is lost
        Assert.Equal(2, await OpenAsync(w));

        Tick(w, list.Tasks[0]);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(1, await w.CountAsync("select count(*) from completion"));
        w.Stand.Add(list, "Plants", due: Day(14));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(2, await OpenAsync(w));
    }
}
