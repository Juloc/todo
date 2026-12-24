using Base.Core;
using Base.Service;
using Todo.Google;
using Todo.Services;

namespace Todo.Tests;

/// <summary>"Aufräumen" and Google: every change and its undo travel through the triggers' outbox, the run starts at once, one refused task holds up no other, and many go on in the next round.</summary>
public class TidyGoogleTests
{
    private const string Acc = "acc-anna";

    private static async Task<(GoogleWorld W, Guid Area, StandList List)> LinkedAsync()
    {
        var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, Acc, "Groceries")).Ok);
        var area = await w.LinkAsync(w.Anna, "Groceries");
        return (w, area, w.ListOf(Acc, "Groceries"));
    }

    private static string Late => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-5).ToString("yyyy-MM-dd");

    private static Task<Result<TidyApplied>> ApplyAsync(GoogleWorld w, Guid run, params (Guid Item, string What)[] items) =>
        w.RunAsync(w.Anna.Token, w.Svc<ApplyTidy>(), new TidyInput(run, 1, [.. items.Select(i => new TidyChoice(i.Item, i.What))]));

    private static async Task<TidyState> StateAsync(GoogleWorld w) => (await w.RunAsync(w.Anna.Token, w.Svc<ReadTidyState>(), new None())).Value;

    private static async Task<bool> DueNowAsync(GoogleWorld w) => (await w.SyncRowAsync(w.Anna.Id))!.NextSyncAt <= DateTimeOffset.UtcNow.AddSeconds(5);

    private static Task<object?> LaterAsync(GoogleWorld w) => w.Kit.SqlAsync("update google_sync set next_sync_at = now() + interval '1 hour'");

    [Fact]
    public async Task A_move_and_a_done_and_their_undo_reach_the_outbox_and_the_run_starts_at_once()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var move = await w.ItemAsync(w.Anna.Id, area, "Move", Late);
        var tick = await w.ItemAsync(w.Anna.Id, area, "Tick", Late);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_outbox"));
        await LaterAsync(w);
        var run = Guid.CreateVersion7();

        Assert.Equal(2, (await ApplyAsync(w, run, (move, "today"), (tick, "done"))).Value.Google);
        Assert.Equal(2, await w.CountAsync("select count(*) from google_outbox where op = 'upsert' and item_id = any($1)", new[] { move, tick }));
        Assert.True(await DueNowAsync(w));
        var state = await StateAsync(w);
        Assert.Equal((2, 2, 2, 0), (state.Changed, state.Google, state.Waiting, state.Refused));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(0, (await StateAsync(w)).Waiting);
        Assert.Equal("completed", list.Tasks.Single(x => x.Title == "Tick").Status);

        await LaterAsync(w);
        var undone = await w.RunAsync(w.Anna.Token, w.Svc<UndoTidy>(), new TidyUndoInput(run));
        Assert.Equal((2, 0, 2), (undone.Value.Undone, undone.Value.Left, undone.Value.Google));
        Assert.Equal(2, await w.CountAsync("select count(*) from google_outbox where op = 'upsert' and item_id = any($1)", new[] { move, tick }));
        Assert.True(await DueNowAsync(w));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal("needsAction", list.Tasks.Single(x => x.Title == "Tick").Status);
        Assert.StartsWith(Late, list.Tasks.Single(x => x.Title == "Move").Due);
    }

    [Fact]
    public async Task One_refused_task_of_five_holds_up_no_other()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var items = new List<Guid>();
        for (var i = 1; i <= 5; i++) items.Add(await w.ItemAsync(w.Anna.Id, area, "n" + i, Late));
        await w.RunSyncAsync(w.Anna.Id);
        w.Stand.RefuseTitle = "n2";
        await ApplyAsync(w, Guid.CreateVersion7(), [.. items.Select(i => (i, "done"))]);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(4, list.Tasks.Count(x => x.Status == "completed"));
        Assert.Equal("needsAction", list.Tasks.Single(x => x.Title == "n2").Status);
        var state = await StateAsync(w);
        Assert.Equal((1, 0), (state.Waiting, state.Refused));
        await w.Kit.SqlAsync("update google_outbox set failed = true");          // after five tries
        state = await StateAsync(w);
        Assert.Equal((0, 1), (state.Waiting, state.Refused));
    }

    [Fact]
    public async Task More_than_one_run_takes_go_on_in_the_next_round()
    {
        var (w, area, list) = await LinkedAsync();
        await using var _ = w;
        var items = new List<Guid>();
        for (var i = 0; i < GoogleSync.MaxWritesPerRun + 5; i++) items.Add(await w.ItemAsync(w.Anna.Id, area, "n" + i, Late));
        await ApplyAsync(w, Guid.CreateVersion7(), [.. items.Select(i => (i, "today"))]);
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(5, await w.CountAsync("select count(*) from google_outbox"));
        Assert.True(await DueNowAsync(w));
        await w.RunSyncAsync(w.Anna.Id);
        Assert.Equal(GoogleSync.MaxWritesPerRun + 5, list.Tasks.Count);
        Assert.False(await DueNowAsync(w));
    }
}
