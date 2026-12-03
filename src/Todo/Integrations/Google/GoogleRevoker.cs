namespace Todo.Google;

/// <summary>
/// Works the revoke queue: each token is sent to Google and leaves the queue only when Google answered 2xx or 400 (already invalid). Anything else (the network, 429, 5xx) keeps it, with a later try that
/// doubles from a minute up to an hour, until the week is over (<see cref="GoogleStore.PurgeRevokeQueueAsync"/>). A disconnect, an account switch, a refused connect and a deleted person all queue first,
/// so a token is never forgotten locally while it still lives at Google.
/// </summary>
public sealed class GoogleRevoker(GoogleStore store, GoogleClient client)
{
    public async Task RunDueAsync(CancellationToken ct)
    {
        foreach (var row in await store.DueRevokesAsync(20, ct))
        {
            if (await client.RevokeAsync(row.Token, ct)) await store.RevokeDoneAsync(row.Id, ct);
            else await store.RevokeFailedAsync(row.Id, row.Attempts, ct);
        }
    }
}
