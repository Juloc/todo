using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Npgsql;
using Todo.Data;
using Todo.Logic;

namespace Todo.Google;

/// <summary>
/// One run of the sync for one person (docs/GOOGLE-SYNC.md, section 3): pull every chosen list since its cursor, then work the outbox. Every change it makes in Todo runs in a transaction with
/// <c>todo.sync = on</c> (no echo), and whether a pair changed is decided by the fingerprint of its fields against what both sides last agreed on, never by a clock alone.
/// </summary>
internal sealed class GoogleSync(NpgsqlDataSource db, GoogleStore store, GoogleTokens tokens, GoogleClient client, GoogleWriter writer, Zones zones, SettingsStore settings, TimeProvider clock)
{
    public const int MaxLinks = 2000, MaxWritesPerRun = 40;

    /// <summary>Runs once for a person. Returns whether it changed anything on either side. Errors of the network or the quota end the run and set the back-off; they never escape.</summary>
    public async Task<bool> RunAsync(Guid userId, CancellationToken ct)
    {
        try
        {
            var token = await tokens.AccessAsync(userId, ct);
            if (token is null) return false;                         // not connected, or the connection was just set to needs_reconnect
            var zone = await ZoneOfAsync(userId, ct);
            var changed = false;
            foreach (var list in await store.ChosenListsAsync(userId, ct)) changed |= await PullListAsync(userId, token, list, zone, ct);
            changed |= await PushAsync(userId, token, ct);
            await store.RunOkAsync(userId, changed, ct);
            return changed;
        }
        catch (GoogleException e) when (e.Failure is GoogleFailure.Auth or GoogleFailure.InvalidGrant)
        {
            await store.SetStatusAsync(userId, "needs_reconnect", "invalid_grant", ct);
            await store.LogAsync(userId, "error", "Google refused the connection: connect again.", ct);
            return false;
        }
        catch (GoogleException e)
        {
            await store.RunFailedAsync(userId, e.Failure.ToString(), ct);
            await store.LogAsync(userId, "error", "A run failed (" + e.Failure + "); trying again later.", ct);
            return false;
        }
    }

    private async Task<TimeZoneInfo> ZoneOfAsync(Guid userId, CancellationToken ct)
    {
        var all = await settings.GetAllAsync(userId, ct);
        static string? Text(string? json) { try { return json is null ? null : JsonSerializer.Deserialize<string>(json); } catch (JsonException) { return null; } }
        return zones.Of(Text(all.GetValueOrDefault(Zones.Key)), Text(all.GetValueOrDefault(Zones.DeviceKey)));
    }

    // ---------- pull ----------

    private async Task<bool> PullListAsync(Guid userId, string token, ListRow list, TimeZoneInfo zone, CancellationToken ct)
    {
        var page = await client.ListTasksAsync(token, list.GoogleId, list.Cursor, ct);
        if (!page.Complete)
        {
            // more than ten pages of changes at once: no half read, no moved cursor, a message
            await db.ExecAsync("update google_list set state = 'too_big' where id = $1", ct, list.Id);
            await store.LogAsync(userId, "error", "A list has too many changes to read at once; it is not synced until it is smaller.", ct);
            return false;
        }
        if (page.Skipped > 0) await store.LogAsync(userId, "skipped", page.Skipped + " task(s) could not be read and were skipped.", ct);
        var changed = false;
        // parents before children, so a child finds its parent's item
        foreach (var t in page.Tasks.OrderBy(t => t.ParentId is null ? 0 : 1).ThenBy(t => t.Updated))
            changed |= await ApplyAsync(userId, list, t, zone, ct);
        var newest = page.Tasks.Count == 0 ? list.Cursor : page.Tasks.Max(t => t.Updated);
        await db.ExecAsync("update google_list set cursor = greatest(coalesce(cursor, $2), $2), synced_at = $3, state = 'ok' where id = $1", ct, list.Id, newest ?? clock.GetUtcNow(), clock.GetUtcNow());
        return changed;
    }

    private sealed record LinkRow(Guid ItemId, string SyncedHash, bool Closed);

    /// <summary>One task, one transaction: the sync's own writes (<c>todo.sync = on</c>) and the link move together.</summary>
    private Task<bool> ApplyAsync(Guid userId, ListRow list, GoogleTask t, TimeZoneInfo zone, CancellationToken ct) =>
        Q.InSyncAsync(db, async q =>
        {
            var link = await q.FirstAsync("select item_id, synced_hash, closed_at is not null from google_link where list_id = $1 and google_id = $2 for update", r => new LinkRow(r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), ct, list.Id, t.Id);

            if (t.Deleted)
            {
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
                await q.ExecAsync("update google_link set google_updated = $2 where item_id = $1", ct, link.ItemId, t.Updated);
                return false;
            }
            if (winner == Winner.Todo)
            {
                if (conflict) await LogAsync(q, userId, "conflict", "Both sides changed item " + link.ItemId + "; Todo's change was newer and is sent.", ct);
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
        var count = (await q.QueryAsync("select count(*) from google_link where user_id = $1", r => r.GetInt64(0), ct, userId))[0];
        if (count >= MaxLinks) { await LogAsync(q, userId, "skipped", "Too many linked items; a new task was not taken over.", ct); return false; }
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
        await q.ExecAsync("insert into google_link (item_id, user_id, list_id, google_id, parent_google_id, synced_hash, google_updated) values ($1, $2, $3, $4, $5, $6, $7)",
            ct, id, userId, list.Id, t.Id, t.ParentId, t.Fields.Fingerprint(), t.Updated);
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
        await q.ExecAsync("update google_link set synced_hash = $2, google_updated = $3 where item_id = $1", ct, id, t.Fields.Fingerprint(), t.Updated);
        // whatever Todo still derives differently (a chore's next day, a chore that is not "done") goes back out
        var after = await ItemSnapshot.LoadAsync(q, id, ct);
        if (after is not null && after.Fields.Fingerprint() != t.Fields.Fingerprint())
        {
            if (item.IsChore && t.Due != after.Due) await LogAsync(q, userId, "skipped", "A chore's day was changed in Google; Todo keeps its own schedule and sends it back.", ct);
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
    internal static Task RemoveByGoogleAsync(NpgsqlDataSource db, GoogleStore store, Guid userId, Guid itemId, CancellationToken ct) =>
        Q.InSyncAsync(db, async q => { await RemoveInTxAsync(q, userId, itemId, ct); return 0; }, ct);

    // ---------- push ----------

    private async Task<bool> PushAsync(Guid userId, string token, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"select {GoogleWriter.Columns} from google_outbox where user_id = $1 and not failed and next_at <= $2 order by id limit $3", GoogleWriter.Read, ct, userId, clock.GetUtcNow(), MaxWritesPerRun);
        var wrote = false;
        foreach (var row in rows)
            wrote |= await writer.SendAsync(row, token, ct) == WriteResult.Done;
        return wrote;
    }
}
