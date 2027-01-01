using Base.Data;
using Npgsql;

namespace Todo.Google;

public enum WriteResult { Done, Postponed, Refused }

internal sealed record LinkInfo(Guid ListId, string GoogleId, bool Closed, string? TitleHash, string? NoteHash);
internal sealed record ListInfo(Guid Id, string GoogleId);
internal sealed record UpsertContext(ItemSnapshot? Item, LinkInfo? Link, ListInfo? List, string? ParentGoogleId, int LinkCount);

/// <summary>An outbox row as the worker takes it.</summary>
internal sealed record OutboxRow(long Id, Guid UserId, Guid? ItemId, string Op, Guid? ListId, string? GoogleId, int Attempts, DateTimeOffset NextAt);

/// <summary>
/// THE write path to Google (docs/GOOGLE-SYNC.md, section 3): it takes an outbox row, reads the item and its link in the database and sends one call. Nothing else in the app writes to Google
/// (<see cref="GoogleClient"/>'s write methods are <c>internal</c> and a test scans the sources). A write that fails for a reason of the network or of the quota is thrown up to the run, which backs off;
/// a refusal of one task is counted on its row and the run goes on.
/// </summary>
internal sealed class GoogleWriter(NpgsqlDataSource db, GoogleClient client, GoogleStore store, TimeProvider clock)
{
    public const int MaxAttempts = 5, MaxParentWaits = 20;

    /// <summary>The columns of <see cref="OutboxRow"/>.</summary>
    public const string Columns = "id, user_id, item_id, op, list_id, google_id, attempts, next_at";
    public static OutboxRow Read(NpgsqlDataReader r) => new(r.GetInt64(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.TextOrNull(5), r.GetInt32(6), r.Time(7));

    /// <summary>The row is done, unless it was touched while the call was out (the trigger sets a new <c>next_at</c>): then it stays for the next run.</summary>
    private Task DoneAsync(Q q, OutboxRow row, CancellationToken ct) => q.ExecAsync("delete from google_outbox where id = $1 and next_at = $2", ct, row.Id, row.NextAt);

    public async Task<WriteResult> SendAsync(OutboxRow row, string token, CancellationToken ct)
    {
        try
        {
            return row.Op == "delete" ? await DeleteAsync(row, token, ct) : await UpsertAsync(row, token, ct);
        }
        catch (GoogleException e) when (e.Failure is GoogleFailure.Forbidden or GoogleFailure.Other)
        {
            // one task refused (a repeating task cannot be a parent, ...): counted on its row, the run goes on; after five tries the row stays failed and visible
            var failed = row.Attempts + 1 >= MaxAttempts;
            await db.ExecAsync("update google_outbox set attempts = attempts + 1, failed = $2, last_error = $3, next_at = now() + interval '5 minutes' where id = $1", ct, row.Id, failed, e.Failure.ToString());
            if (failed) await store.LogAsync(row.UserId, "error", "A task was refused by Google five times and is not sent any more (" + e.Failure + ").", ct);
            return WriteResult.Refused;
        }
    }

    private async Task<WriteResult> DeleteAsync(OutboxRow row, string token, CancellationToken ct)
    {
        var listGoogleId = await db.ScalarAsync<string>("select google_id from google_list where id = $1", ct, row.ListId);
        if (listGoogleId is not null)
        {
            try { await client.DeleteTask(token, listGoogleId, row.GoogleId!, ct); }
            catch (GoogleException e) when (e.Failure is GoogleFailure.NotFound or GoogleFailure.Gone) { /* it is gone already */ }
        }
        await db.ExecAsync("delete from google_outbox where id = $1", ct, row.Id);
        return WriteResult.Done;
    }

    private async Task<WriteResult> UpsertAsync(OutboxRow row, string token, CancellationToken ct)
    {
        // what the item and its link say now (the row carries no values)
        var ctx = await Q.InTxAsync(db, async q =>
        {
            var snap = await ItemSnapshot.LoadAsync(q, row.ItemId!.Value, ct);
            if (snap is null) return new UpsertContext(null, null, null, null, 0);
            var l = await q.FirstAsync("select list_id, google_id, closed_at, title_hash, note_hash from google_link where item_id = $1", r => new LinkInfo(r.GetGuid(0), r.GetString(1), !r.IsDBNull(2), r.TextOrNull(3), r.TextOrNull(4)), ct, snap.Row.Id);
            var gl = snap.AreaId is { } area && snap.OwnerId == row.UserId
                ? await q.FirstAsync("select id, google_id from google_list where area_id = $1 and user_id = $2 and chosen and state <> 'gone'", r => new ListInfo(r.GetGuid(0), r.GetString(1)), ct, area, row.UserId)
                : null;
            string? parent = null;
            if (snap.ParentId is { } p) parent = await q.QueryAsync("select google_id from google_link where item_id = $1 and closed_at is null", r => r.GetString(0), ct, p) is [var pg] ? pg : null;
            var count = (await q.QueryAsync("select count(*) from google_link where user_id = $1", r => r.GetInt64(0), ct, row.UserId))[0];
            return new UpsertContext(snap, l, gl, parent, (int)count);
        }, ct);
        var (item, link, list, parentGoogleId, linkCount) = ctx;

        // not eligible any more (dropped, in the bin, moved out of the area, made the household's, the list unlinked): the trigger took care of the task, nothing to send
        if (item is null || item.Row.State == "dropped" || item.Binned || list is null || (link is { } lk && (lk.Closed || lk.ListId != list.Id)))
        {
            await db.ExecAsync("delete from google_outbox where id = $1", ct, row.Id);
            return WriteResult.Done;
        }
        var fields = item.Fields;
        var titleHash = TaskJson.TextHash(fields.Title);
        var noteHash = TaskJson.TextHash(fields.Note);

        // a repeat of Google's own: Google makes the next task, so none is sent while the series there lives (up to a week past the day it is expected)
        var series = await Q.InTxAsync(db, q => SeriesSync.OfItemAsync(q, item.Row.Id, ct), ct);
        if (series is not null && link is null)
        {
            if (item.Due >= DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-7))
            {
                await db.ExecAsync("delete from google_outbox where id = $1", ct, row.Id);
                return WriteResult.Done;
            }
            await Q.InTxAsync(db, async q => { await SeriesSync.LogAsync(q, row.UserId, "no next task", ct); return 0; }, ct);
        }
        // ticked here: the task at Google is completed, not moved on
        if (series is not null && link is not null && item.Row.LastDueOn >= series.NextDue)
        {
            await client.PatchTask(token, list.GoogleId, link.GoogleId, TaskJson.Body(fields with { Due = series.NextDue, Done = true }, false, false), ct);
            await Q.InSyncAsync(db, async q =>
            {
                await SeriesSync.UnlinkAsync(q, item.Row.Id, ct);
                await SeriesSync.LogAsync(q, row.UserId, "completed from To-Do", ct);
                return 0;
            }, ct);
            return WriteResult.Done;
        }

        GoogleTask task;
        if (link is null)
        {
            if (linkCount >= GoogleSync.MaxLinks)
            {
                await db.ExecAsync("update google_outbox set failed = true, last_error = 'limit' where id = $1", ct, row.Id);
                await store.LogAsync(row.UserId, "skipped", "Too many linked items; this one is not sent.", ct);
                return WriteResult.Refused;
            }
            if (item.ParentId is not null && parentGoogleId is null)
            {
                // the parent has no open task. Only a parent that is itself waiting in the outbox may still get one: this line waits a minute for it (a bounded number of times). A parent that never will
                // (dropped, its link closed, not eligible) ends this row with a log line: a line is not sent as a task of its own (children are not sent, docs/GOOGLE-SYNC.md, section 1)
                var parentWaits = await db.ScalarAsync<bool>("select exists (select 1 from google_outbox where item_id = $1 and op = 'upsert' and not failed)", ct, item.ParentId);
                if (parentWaits && row.Attempts < MaxParentWaits)
                {
                    await db.ExecAsync("update google_outbox set next_at = now() + interval '1 minute', attempts = attempts + 1 where id = $1", ct, row.Id);
                    return WriteResult.Postponed;
                }
                if (parentWaits) await db.ExecAsync("update google_outbox set failed = true, last_error = 'parent' where id = $1", ct, row.Id);
                else await db.ExecAsync("delete from google_outbox where id = $1", ct, row.Id);
                await store.LogAsync(row.UserId, "skipped", "A line was not sent: its parent has no task in Google.", ct);
                return WriteResult.Refused;
            }
            task = await client.InsertTask(token, list.GoogleId, TaskJson.Body(fields), parentGoogleId, ct);
            // The link is written at once with the answer: a crash between the call and this line leaves a duplicate in Google, never in Todo (docs/GOOGLE-SYNC.md, section 2). The item is locked and its
            // eligibility looked at again first: it may have become the household's (or left the area) while the call was out, and then the trigger had no link to queue a delete for. The task would
            // keep the item's title in Google; so a delete is queued for it instead of the link.
            await Q.InTxAsync(db, async q =>
            {
                var again = await ItemSnapshot.LoadAsync(q, item.Row.Id, ct, forUpdate: true);
                var stillEligible = again is { Row.State: not "dropped", Binned: false } && again.OwnerId == row.UserId && again.AreaId is { } a
                    && (await q.QueryAsync("select 1 from google_list where id = $1 and area_id = $2 and chosen and state <> 'gone'", r => r.GetInt32(0), ct, list.Id, a)).Count > 0;
                if (stillEligible)
                {
                    await q.ExecAsync("""
                        insert into google_link (item_id, user_id, list_id, google_id, parent_google_id, synced_hash, google_updated, title_hash, note_hash) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
                        on conflict (item_id) do update set list_id = $3, google_id = $4, parent_google_id = $5, synced_hash = $6, google_updated = $7, title_hash = $8, note_hash = $9, closed_at = null
                        """, ct, item.Row.Id, row.UserId, list.Id, task.Id, parentGoogleId, fields.Fingerprint(), task.Updated, titleHash, noteHash);
                    await DoneAsync(q, row, ct);
                }
                else
                {
                    await q.ExecAsync("insert into google_outbox (user_id, op, list_id, google_id) values ($1, 'delete', $2, $3) on conflict do nothing", ct, row.UserId, list.Id, task.Id);
                    await q.ExecAsync("delete from google_outbox where id = $1", ct, row.Id);
                }
                return 0;
            }, ct);
            return WriteResult.Done;
        }
        // a text is sent only when Todo changed it since both sides agreed: Google may hold more than Todo read (a long note or title is cut on read), and that must not be shortened by a tick
        var sendTitle = link.TitleHash != titleHash;
        var sendNote = link.NoteHash != noteHash;
        try { task = await client.PatchTask(token, list.GoogleId, link.GoogleId, TaskJson.Body(fields, sendTitle, sendNote), ct); }
        catch (GoogleException e) when (e.Failure is GoogleFailure.NotFound or GoogleFailure.Gone)
        {
            // the task is gone at Google: the item is removed with its Undo, as for a deleted task
            await GoogleSync.RemoveByGoogleAsync(db, row.UserId, item.Row.Id, ct);
            await db.ExecAsync("delete from google_outbox where id = $1", ct, row.Id);
            return WriteResult.Done;
        }
        await Q.InTxAsync(db, async q =>
        {
            await q.ExecAsync("update google_link set synced_hash = $2, google_updated = $3, title_hash = case when $4::boolean then $5 else title_hash end, note_hash = case when $6::boolean then $7 else note_hash end where item_id = $1",
                ct, item.Row.Id, fields.Fingerprint(), task.Updated, sendTitle, titleHash, sendNote, noteHash);
            await DoneAsync(q, row, ct);
            if (series is not null && fields.Due is { } day) await q.ExecAsync("update google_series set next_due = $2 where item_id = $1", ct, item.Row.Id, day);
            return 0;
        }, ct);
        return WriteResult.Done;
    }
}
