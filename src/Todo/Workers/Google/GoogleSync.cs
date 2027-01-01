using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Base.Web.Settings;
using Npgsql;
using Todo.Data;
using Todo.Logic;

namespace Todo.Google;

/// <summary>
/// One run of the sync for one person (docs/GOOGLE-SYNC.md, section 3): pull every chosen list since its cursor, then work the outbox. Every change it makes in Todo runs in a transaction with
/// <c>todo.sync = on</c> (no echo), and whether a pair changed is decided by the fingerprint of its fields against what both sides last agreed on, never by a clock alone.
/// </summary>
internal sealed class GoogleSync(NpgsqlDataSource db, GoogleStore store, OutsideTokens tokens, GoogleClient client, GoogleWriter writer, Zones zones, SettingsStore settings, TimeProvider clock, Base.Web.LiveHub hub)
{
    public const int MaxLinks = 2000, MaxWritesPerRun = 40;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> Turns = new();

    /// <summary>
    /// Runs once for a person. Returns whether it changed anything on either side. Errors of the network or the quota end the run and set the back-off; they never escape. The access token is the base's
    /// (<see cref="OutsideTokens"/>: refreshed one at a time, a refused refresh token or a second 401 turns the connection into "connect again").
    /// </summary>
    public async Task<bool> RunAsync(Guid userId, CancellationToken ct)
    {
        // one run at a time for a person: two at once would both take a new task in
        var turn = Turns.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await turn.WaitAsync(ct);
        try { return await TryAsync(userId, ct); }
        finally { turn.Release(); foreach (var region in GoogleLive.Regions) hub.PublishRegion(GoogleLive.Topic(userId), region); }          // the Google page that is open says how it went
    }

    private async Task<bool> TryAsync(Guid userId, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            string? token;
            try { token = await tokens.AccessTokenAsync(userId, GoogleProvider.Name, ct); }
            catch (OutsideException e)
            {
                // the account could not be asked for a token right now: back off, the connection stays
                await store.RunFailedAsync(userId, "Token" + e.Failure, ct);
                return false;
            }
            if (token is null) return false;                         // not connected, or the base set "connect again" (a refused refresh token)
            try { return await RunOnceAsync(userId, token, ct); }
            catch (GoogleException e) when (e.Failure == GoogleFailure.Auth)
            {
                // one 401 is no reason to give up: the saved access token may just be stale. The base notes it and says whether to ask for a fresh token once more, or the person must connect again
                var verdict = await tokens.RejectedAsync(userId, GoogleProvider.Name, token, ct);
                if (verdict == OutsideRejection.Retry && attempt == 0) continue;
                if (verdict == OutsideRejection.Reconnect) await store.LogAsync(userId, "error", "Google refused the connection: connect again.", ct);
                else await store.RunFailedAsync(userId, e.Failure.ToString(), ct);
                return false;
            }
            catch (GoogleException e)
            {
                await store.RunFailedAsync(userId, e.Failure.ToString(), ct);
                await store.LogAsync(userId, "error", "A run failed (" + e.Failure + "); trying again later.", ct);
                return false;
            }
        }
    }

    private async Task<bool> RunOnceAsync(Guid userId, string token, CancellationToken ct)
    {
        var zone = await ZoneOfAsync(userId, ct);
        var changed = false;
        foreach (var list in await store.ChosenListsAsync(userId, ct))
        {
            try { changed |= await PullListAsync(userId, token, list, zone, ct); }
            catch (GoogleException e) when (e.Failure is GoogleFailure.NotFound or GoogleFailure.Gone)
            {
                // this list is gone at Google (deleted, or not this account's): it is marked, the items stay, the other lists go on
                await db.ExecAsync("update google_list set state = 'gone' where id = $1", ct, list.Id);
                await store.LogAsync(userId, "error", "A linked list no longer exists in Google; it is not synced any more.", ct);
            }
        }
        changed |= await PushAsync(userId, token, ct);
        await store.RunOkAsync(userId, changed, ct);
        return changed;
    }

    private async Task<TimeZoneInfo> ZoneOfAsync(Guid userId, CancellationToken ct)
    {
        var all = await settings.GetAllAsync(userId, ct);
        static string? Text(string? json) { try { return json is null ? null : JsonSerializer.Deserialize<string>(json); } catch (JsonException) { return null; } }
        return zones.Of(Text(all.GetValueOrDefault(Zones.Key)), Text(all.GetValueOrDefault(Zones.DeviceKey)));
    }

    // ---------- pull ----------

    /// <summary>The runs that may not read a task before the cursor goes past it anyway (a task Google keeps sending in a shape we cannot read must not hold a list back for ever).</summary>
    public const int MaxSkipRuns = 5;

    private async Task<bool> PullListAsync(Guid userId, string token, ListRow list, TimeZoneInfo zone, CancellationToken ct)
    {
        // a big list is read over several runs: the scan goes on at its page token with the updatedMin it began with, and the cursor moves only when the scan is complete
        var resuming = list.ResumeToken is not null;
        TaskPage page;
        try { page = await client.ListTasksAsync(token, list.GoogleId, resuming ? list.ResumeMin : list.Cursor, list.ResumeToken, ct); }
        catch (GoogleException e) when (resuming && e.Failure == GoogleFailure.Other)
        {
            // the page token ran out: begin the scan again next run
            await db.ExecAsync("update google_list set resume_token = null, resume_min = null, resume_newest = null where id = $1", ct, list.Id);
            await store.LogAsync(userId, "error", "A big list could not be read on; it starts again.", ct);
            return false;
        }
        if (page.Skipped > 0) await store.LogAsync(userId, "skipped", page.Skipped + " task(s) could not be read (unreadable" + (page.SkippedIds.Any(i => i is not null) ? ", ids " + string.Join(' ', page.SkippedIds.OfType<string>().Take(5)) : "") + ").", ct);
        var changed = false;
        // parents before children, so a child finds its parent's item
        foreach (var t in page.Tasks.OrderBy(t => t.ParentId is null ? 0 : 1).ThenBy(t => t.Updated))
            changed |= await ApplyAsync(userId, list, t, zone, ct);
        await Q.InSyncAsync(db, async q => { await SeriesSync.DetectAsync(q, userId, list.Id, ct); return 0; }, ct);
        var now = clock.GetUtcNow();
        DateTimeOffset? newest = page.Tasks.Count == 0 ? list.ResumeNewest : (list.ResumeNewest is { } r && r > page.Tasks.Max(t => t.Updated) ? r : page.Tasks.Max(t => t.Updated));
        if (page.NextPageToken is { } next)
        {
            if (!resuming) await store.LogAsync(userId, "skipped", "A list is big; it is read over several runs.", ct);
            await db.ExecAsync("update google_list set resume_token = $2, resume_min = $3, resume_newest = $4, state = 'catching_up', synced_at = $5 where id = $1", ct, list.Id, next, resuming ? list.ResumeMin : list.Cursor, newest, now);
        }
        else if (page.Skipped > 0 && list.SkipRuns < MaxSkipRuns)
        {
            // the cursor waits, so the unreadable task is looked at again next run (bounded); everything else is applied again harmlessly
            await db.ExecAsync("update google_list set resume_token = null, resume_min = null, resume_newest = null, skip_runs = skip_runs + 1, state = 'ok', synced_at = $2 where id = $1", ct, list.Id, now);
        }
        else
        {
            await db.ExecAsync("update google_list set cursor = case when $2::timestamptz is null then cursor else greatest(coalesce(cursor, $2), $2) end, resume_token = null, resume_min = null, resume_newest = null, skip_runs = 0, state = 'ok', synced_at = $3 where id = $1",
                ct, list.Id, newest, now);
        }
        return changed;
    }

    private sealed record LinkRow(Guid ItemId, string SyncedHash, bool Closed);

    /// <summary>One task, one transaction: the sync's own writes (<c>todo.sync = on</c>) and the link move together.</summary>
    private Task<bool> ApplyAsync(Guid userId, ListRow list, GoogleTask t, TimeZoneInfo zone, CancellationToken ct) =>
        Q.InSyncAsync(db, async q =>
        {
            var link = await q.FirstAsync("select item_id, synced_hash, closed_at is not null from google_link where list_id = $1 and google_id = $2 for update", r => new LinkRow(r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), ct, list.Id, t.Id);

            var series = link is null ? null : await SeriesSync.OfItemAsync(q, link.ItemId, ct);
            if (series is not null && link is { Closed: false })
            {
                if (t.Completed)
                {
                    // a title or note Google changed with the tick is taken, ours stays in the history
                    if (await ItemSnapshot.LoadAsync(q, link.ItemId, ct, forUpdate: true) is { } before)
                        await SeriesSync.TakeTextAsync(q, before, t.Title, t.Notes, ct);
                    await SeriesSync.CompleteAsync(q, userId, link.ItemId, t, zone, ct);
                    await SeriesSync.UnlinkAsync(q, link.ItemId, ct);
                    await SeriesSync.LogAsync(q, userId, t.Deleted ? "completed deleted" : t.Hidden ? "completed hidden" : "completed stays", ct);
                    return true;
                }
                // the occurrence is gone, the item and its history stay
                if (t.Deleted)
                {
                    await SeriesSync.UnlinkAsync(q, link.ItemId, ct);
                    await SeriesSync.LogAsync(q, userId, "open task deleted", ct);
                    return true;
                }
            }
            if (t.Deleted)
            {
                await q.ExecAsync("delete from google_skipped where list_id = $1 and google_id = $2", ct, list.Id, t.Id);
                if (link is null || link.Closed) return false;
                await RemoveInTxAsync(q, userId, link.ItemId, ct);
                return true;
            }
            if (link is null) return await CreateItemAsync(q, userId, list, t, zone, ct);
            if (link.Closed) return false;
            if (t.Hidden)
            {
                // a completed task that Google's "clear completed" hid: housekeeping, not a removal. The item stays as it is, nothing is written any more
                await q.ExecAsync("update google_link set closed_at = now(), google_updated = $2 where item_id = $1", ct, link.ItemId, t.Updated);
                await LogAsync(q, userId, "closed", "A completed task was hidden in Google; its item stays as it is.", ct);
                return false;
            }

            var item = await ItemSnapshot.LoadAsync(q, link.ItemId, ct, forUpdate: true);
            if (item is null || item.Row.State == "dropped") return false;
            var (winner, conflict) = Conflicts.Decide(link.SyncedHash, t.Fields, item.Fields, t.Updated, item.UpdatedAt);
            if (winner == Winner.Nobody)
            {
                // Google's fields are what both agreed on: a link made before the hashes existed learns them here
                await q.ExecAsync("update google_link set google_updated = $2, title_hash = coalesce(title_hash, $3), note_hash = coalesce(note_hash, $4) where item_id = $1", ct, link.ItemId, t.Updated, TaskJson.TextHash(t.Title), TaskJson.TextHash(t.Notes));
                return false;
            }
            if (winner == Winner.Todo)
            {
                if (conflict) await LogAsync(q, userId, "conflict", "Both sides changed item " + link.ItemId + "; To-Do's change was newer; the fields To-Do changed are sent, the title and note it did not change stay as Google has them.", ct);
                else await q.ExecAsync("update google_link set title_hash = coalesce(title_hash, $2), note_hash = coalesce(note_hash, $3) where item_id = $1", ct, link.ItemId, TaskJson.TextHash(t.Title), TaskJson.TextHash(t.Notes));
                await q.ExecAsync(EnqueueSql, ct, userId, link.ItemId);
                return false;
            }
            var overwroteTick = conflict && item.Row.State == "done" && !t.Completed;
            await ApplyGoogleToItemAsync(q, userId, item, t, zone, ct);
            if (conflict) await LogAsync(q, userId, "conflict", "Both sides changed item " + link.ItemId + "; Google's change was newer and is kept" + (overwroteTick ? " (a tick was overwritten)" : "") + ".", ct);
            return true;
        }, ct);

    /// <summary>One row per item that must be looked at; the sync's own queueing (its writes skip the trigger).</summary>
    internal const string EnqueueSql = """
        insert into google_outbox (user_id, item_id, op) values ($1, $2, 'upsert')
        on conflict (item_id) where op = 'upsert' do update set next_at = now(), attempts = 0, failed = false, last_error = null
        """;

    private static async Task LogAsync(Q q, Guid userId, string kind, string detail, CancellationToken ct)
    {
        await q.ExecAsync("insert into google_log (user_id, kind, detail) values ($1, $2, $3)", ct, userId, kind, detail);
        await q.ExecAsync(GoogleStore.TrimLogSql, ct, userId);
    }

    private async Task<bool> CreateItemAsync(Q q, Guid userId, ListRow list, GoogleTask t, TimeZoneInfo zone, CancellationToken ct)
    {
        if (t.Hidden && t.Completed) return false;                    // history that Google already hid: not imported
        // its item was deleted (or left the link) here and the delete is still waiting in the outbox: the task is on its way out, not new
        if ((await q.QueryAsync("select 1 from google_outbox where op = 'delete' and list_id = $1 and google_id = $2", r => r.GetInt32(0), ct, list.Id, t.Id)).Count > 0) return false;
        // its item is unlinked but paired (in the bin when the list was linked again): the task is not a new item
        if ((await q.QueryAsync("select 1 from google_unlinked where user_id = $1 and list_google_id = $2 and google_id = $3", r => r.GetInt32(0), ct, userId, list.GoogleId, t.Id)).Count > 0) return false;
        if (await SeriesSync.TakeAsync(q, userId, list.Id, t, zone, ct)) return true;
        var count = (await q.QueryAsync("select count(*) from google_link where user_id = $1", r => r.GetInt64(0), ct, userId))[0];
        if (count >= MaxLinks)
        {
            // Google sends the task again at every run (the cursor rests on its own time): it is told once, not at every run
            if (await q.ExecAsync("insert into google_skipped (list_id, google_id, reason) values ($1, $2, 'limit') on conflict do nothing", ct, list.Id, t.Id) == 1)
                await LogAsync(q, userId, "skipped", "Too many linked items; a new task was not taken over.", ct);
            return false;
        }
        await q.ExecAsync("delete from google_skipped where list_id = $1 and google_id = $2", ct, list.Id, t.Id);
        Guid? parent = null;
        if (t.ParentId is { } pg)
        {
            // one level: a task below a subtask is attached to the subtask's own parent
            var p = await q.QueryAsync("select l.item_id, i.parent_id from google_link l join item i on i.id = l.item_id where l.list_id = $1 and l.google_id = $2 and l.closed_at is null", r => (Item: r.GetGuid(0), Parent: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1)), ct, list.Id, pg);
            if (p.Count == 1) parent = p[0].Parent ?? p[0].Item;
        }
        var id = Ids.New();
        var title = t.Title.Length > 0 ? t.Title : "(no title)";
        await q.ExecAsync("""
            insert into item (id, owner_id, area_id, parent_id, title, note, due_on, state, created_by, created_at, updated_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $2, $9, $9)
            """, ct, id, userId, list.AreaId, parent, title, t.Notes, t.Due, t.Completed ? "done" : "open", t.Updated);
        if (parent is { } holder) await q.ExecAsync("update item set holds = 'checklist' where id = $1 and holds is null", ct, holder);
        if (t.Completed) await AddCompletionAsync(q, userId, id, t, zone, null, ct);
        await q.ExecAsync("insert into google_link (item_id, user_id, list_id, google_id, parent_google_id, synced_hash, google_updated, title_hash, note_hash) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)",
            ct, id, userId, list.Id, t.Id, t.ParentId, t.Fields.Fingerprint(), t.Updated, TaskJson.TextHash(t.Title), TaskJson.TextHash(t.Notes));
        await SeriesSync.RememberAsync(q, list.Id, t.Id, id, title, ct);
        return true;
    }

    private static async Task AddCompletionAsync(Q q, Guid userId, Guid item, GoogleTask t, TimeZoneInfo zone, DateOnly? settles, CancellationToken ct)
    {
        var at = t.CompletedAt ?? t.Updated;
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        await q.ExecAsync("insert into completion (id, item_id, done_by, done_on, done_at, due_on, source) values ($1, $2, $3, $4, $5, $6, 'google')", ct, Ids.New(), item, userId, day, at, settles ?? t.Due);
    }

    /// <summary>Google's change is kept: its fields go into the item, a tick becomes a completion, and what Todo derives itself (a chore's day) is queued to go back.</summary>
    private async Task ApplyGoogleToItemAsync(Q q, Guid userId, ItemSnapshot item, GoogleTask t, TimeZoneInfo zone, CancellationToken ct)
    {
        var id = item.Row.Id;
        var title = t.Title.Length > 0 ? t.Title : item.Row.Title;
        if (item.IsChore)
        {
            // the schedule is Todo's: Google's day is not taken (it is put back below); title, note and a tick are
            if (t.Completed)
            {
                var settles = item.Row.Rule is { } r && item.Row.StartsOn is { } s ? Recurrence.Next(r, s, item.Row.LastDoneOn, item.Row.LastDueOn) : (DateOnly?)null;
                await AddCompletionAsync(q, userId, id, t, zone, settles, ct);
            }
            await q.ExecAsync("update item set title = $2, note = $3, version = version + 1, updated_at = $4 where id = $1", ct, id, title, t.Notes, t.Updated);
        }
        else
        {
            await q.ExecAsync("update item set title = $2, note = $3, due_on = $4, version = version + 1, updated_at = $5 where id = $1", ct, id, title, t.Notes, t.Due, t.Updated);
            if (t.Completed && item.Row.State != "done")
            {
                await AddCompletionAsync(q, userId, id, t, zone, null, ct);
                await q.ExecAsync("update item set state = 'done' where id = $1", ct, id);
            }
            else if (!t.Completed && item.Row.State == "done")
            {
                // opened again in Google: the newest completion goes into the trash (ten minutes to take it back), as a removal by hand does; the history is never deleted silently
                await q.ExecAsync("""
                    with gone as (delete from completion where id = (select id from completion where item_id = $1 order by done_at desc limit 1) returning *)
                    insert into completion_trash (id, item_id, done_by, done_on, done_at, entered_at, due_on, source, removed_by)
                    select id, item_id, done_by, done_on, done_at, entered_at, due_on, source, $2 from gone
                    """, ct, id, userId);
                await q.ExecAsync("update item set state = 'open' where id = $1", ct, id);
            }
        }
        await q.ExecAsync("update google_link set synced_hash = $2, google_updated = $3, title_hash = $4, note_hash = $5 where item_id = $1", ct, id, t.Fields.Fingerprint(), t.Updated, TaskJson.TextHash(t.Title), TaskJson.TextHash(t.Notes));
        // whatever Todo still derives differently (a chore's next day, a chore that is not "done") goes back out
        var after = await ItemSnapshot.LoadAsync(q, id, ct);
        if (after is not null && after.Fields.Fingerprint() != t.Fields.Fingerprint())
        {
            if (item.IsChore && t.Due != after.Due) await LogAsync(q, userId, "skipped", "A chore's day was changed in Google; To-Do keeps its own schedule and sends it back.", ct);
            await q.ExecAsync(EnqueueSql, ct, userId, id);
        }
    }

    // ---------- deletes ----------

    private static async Task RemoveInTxAsync(Q q, Guid userId, Guid itemId, CancellationToken ct)
    {
        // removed with its Undo: hidden from the lists, history kept, restorable for 30 days (RestoreSyncRemoval); the link ends
        await q.ExecAsync("update item set state = 'dropped', removed_by_sync_at = now(), version = version + 1 where id = $1 and state <> 'dropped'", ct, itemId);
        await q.ExecAsync("delete from google_link where item_id = $1", ct, itemId);
        await q.ExecAsync("delete from google_outbox where item_id = $1 and op = 'upsert'", ct, itemId);
        await LogAsync(q, userId, "removed", "Item " + itemId + " was removed because its task was deleted in Google. It can be restored for 30 days.", ct);
    }

    /// <summary>The task is gone at Google (a write found it deleted): the item is removed with its Undo.</summary>
    internal static Task RemoveByGoogleAsync(NpgsqlDataSource db, Guid userId, Guid itemId, CancellationToken ct) =>
        Q.InSyncAsync(db, async q => { await RemoveInTxAsync(q, userId, itemId, ct); return 0; }, ct);

    // ---------- push ----------

    private async Task<bool> PushAsync(Guid userId, string token, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"select {GoogleWriter.Columns} from google_outbox where user_id = $1 and not failed and next_at <= $2 order by id limit $3", GoogleWriter.Read, ct, userId, clock.GetUtcNow(), MaxWritesPerRun);
        var wrote = false;
        foreach (var row in rows)
            wrote |= await writer.SendAsync(row, token, ct) == WriteResult.Done;
        // the list row of "Aufräumen" counts how far Google is
        if (rows.Count > 0) hub.PublishRegion(Todo.Services.Tidy.Topic(userId), Todo.Services.Tidy.Region);
        return wrote;
    }
}
