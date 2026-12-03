using Base.Data;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Todo.Google;

/// <summary>
/// The timed work of the Google sync (docs/GOOGLE-SYNC.md, section 3): every 30 seconds it revokes the tokens of deleted people, tidies, and runs the sync for the people whose time has come, ONE at a time
/// (never a burst). It takes its own scope and never a request's caller. A failure of one person never stops the loop. The tick is a field so a test can run one round itself.
/// </summary>
internal sealed class GoogleSyncWorker(GoogleStore store, GoogleSync sync, GoogleClient client, NpgsqlDataSource db, ILogger<GoogleSyncWorker> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            do
            {
                try { await RoundAsync(stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Google sync round failed ({Type}).", e.GetType().Name); }   // never the text: it can carry a name
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>One round: revoke, tidy, then the people who are due.</summary>
    public async Task RoundAsync(CancellationToken ct)
    {
        foreach (var token in await store.TakeRevokeQueueAsync(ct)) await client.RevokeAsync(token, ct);
        await store.PurgeRevokeQueueAsync(ct);
        // a removed item with no history is deleted for good after the 30 days of its Undo; one with completions stays (the history is the owner's, scope rule 2)
        await db.ExecAsync("delete from item i where i.state = 'dropped' and i.removed_by_sync_at < now() - interval '30 days' and not exists (select 1 from completion k where k.item_id = i.id)", ct);
        foreach (var user in await store.DuePeopleAsync(5, ct))
        {
            try { await sync.RunAsync(user, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("Google sync of a person failed ({Type}).", e.GetType().Name);
                await store.RunFailedAsync(user, "internal", ct);
            }
        }
    }
}

/// <summary>With the stand-in on, the start stops when a real client is stored: a real secret must never meet a made-up server.</summary>
internal sealed class GoogleStandInCheck(GoogleStore store, GoogleStandInGuard guard) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (guard.On && await store.GetClientAsync(ct) is { } c && guard.Refuses(c.ClientId))
            throw new InvalidOperationException("The Google stand-in is on (TODO_GOOGLE_STANDIN) but a real client is stored: switch it off or remove the client.");
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
