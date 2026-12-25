using Base.Data;
using Npgsql;

namespace Todo.Google;

/// <summary>
/// The timed work of the Google sync (docs/GOOGLE-SYNC.md, section 3): every 30 seconds, or at once when somebody asked for it (<see cref="GoogleWake"/>), it tidies and runs the sync for the people whose time has come, ONE at a time (never a burst). The queue of tokens to revoke is the
/// base's (<c>OutsideRevoker</c>). It takes its own scope and never a request's caller. A failure of one person never stops the loop. The tick is a field so a test can run one round itself.
/// </summary>
internal sealed class GoogleSyncWorker(GoogleStore store, GoogleSync sync, NpgsqlDataSource db, GoogleWake wake, ILogger<GoogleSyncWorker> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                try { await RoundAsync(stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Google sync round failed ({Type}).", e.GetType().Name); }   // never the text: it can carry a name
                await wake.WaitAsync(Tick, stop);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    /// <summary>One round: tidy, then the people who are due.</summary>
    public async Task RoundAsync(CancellationToken ct)
    {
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
