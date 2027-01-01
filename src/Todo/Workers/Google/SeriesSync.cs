using Todo.Logic;

namespace Todo.Google;

internal sealed record SeriesRow(Guid ListId, string TitleKey, Guid ItemId, DateOnly NextDue);

/// <summary>
/// The repeats of Google's own during a sync (docs/GOOGLE-SYNC.md): what came is remembered by title, a steady series is asked about once, and for a series the person said yes to the next task is linked to its one item.
/// The log lines "google-repeat: ..." say which way Google behaves.
/// </summary>
internal static class SeriesSync
{
    public static Task RememberAsync(Q q, Guid list, string googleId, Guid item, string title, CancellationToken ct) =>
        q.ExecAsync("insert into google_series_task (list_id, google_id, item_id, title_key) values ($1, $2, $3, $4)", ct, list, googleId, item, Series.Key(title));

    public static Task<SeriesRow?> OfItemAsync(Q q, Guid item, CancellationToken ct) =>
        q.FirstAsync("select list_id, title_key, item_id, next_due from google_series where item_id = $1 and answer = 'yes'", Read, ct, item);

    private static SeriesRow Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetFieldValue<DateOnly>(3));

    public static async Task LogAsync(Q q, Guid user, string words, CancellationToken ct)
    {
        await q.ExecAsync("insert into google_log (user_id, kind, detail) values ($1, 'series', $2)", ct, user, "google-repeat: " + words);
        await q.ExecAsync(GoogleStore.TrimLogSql, ct, user);
    }

    /// <summary>The occurrence at Google is over for us: the link goes (so nothing more is written to it), its id stays remembered so it is never imported again.</summary>
    public static async Task UnlinkAsync(Q q, Guid item, CancellationToken ct)
    {
        await q.ExecAsync("insert into google_series_task (list_id, google_id, item_id, title_key) select s.list_id, l.google_id, l.item_id, s.title_key from google_link l join google_series s on s.item_id = l.item_id and s.list_id = l.list_id where l.item_id = $1 and not exists (select 1 from google_series_task t where t.list_id = l.list_id and t.google_id = l.google_id)", ct, item);
        await q.ExecAsync("delete from google_link where item_id = $1", ct, item);
        await q.ExecAsync("delete from google_outbox where item_id = $1 and op = 'upsert'", ct, item);
    }

    /// <summary>
    /// A task with no link, before an item is made of it. True: the series took it (or it is an old occurrence of it), nothing new is made. A second open task of the title is not taken: two at once are two tasks.
    /// </summary>
    public static async Task<bool> TakeAsync(Q q, Guid user, Guid list, GoogleTask t, TimeZoneInfo zone, CancellationToken ct)
    {
        var series = await q.FirstAsync("select list_id, title_key, item_id, next_due from google_series where list_id = $1 and title_key = $2 and answer = 'yes' and item_id is not null for update", Read, ct, list, Series.Key(t.Title));
        if (series is null) return false;
        if ((await q.QueryAsync("select 1 from item where id = $1 and state <> 'dropped' and deleted_at is null", r => 1, ct, series.ItemId)).Count == 0) return false;
        var known = (await q.QueryAsync("select 1 from google_series_task where list_id = $1 and google_id = $2", r => 1, ct, list, t.Id)).Count > 0;
        if (t.Completed)
        {
            if (known) return true;                              // what was ticked stays ticked, never a second time
            await CompleteAsync(q, user, series.ItemId, t, zone, ct);
            await RememberAsync(q, list, t.Id, series.ItemId, t.Title, ct);
            await LogAsync(q, user, "completed task seen first", ct);
            return true;
        }
        if (known && (t.Due is null || t.Due < series.NextDue)) return true;
        if ((await q.QueryAsync("select 1 from google_link where item_id = $1", r => 1, ct, series.ItemId)).Count > 0) return false;
        var due = t.Due ?? series.NextDue;
        await q.ExecAsync("update item set starts_on = $2, version = version + 1, updated_at = now() where id = $1", ct, series.ItemId, due);
        await q.ExecAsync("update google_series set next_due = $3 where list_id = $1 and title_key = $2", ct, list, series.TitleKey, due);
        await q.ExecAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash, google_updated, title_hash, note_hash) values ($1, $2, $3, $4, $5, $6, $7, $8)",
            ct, series.ItemId, user, list, t.Id, t.Fields.Fingerprint(), t.Updated, TaskJson.TextHash(t.Title), TaskJson.TextHash(t.Notes));
        await LogAsync(q, user, known ? "same id" : "new id", ct);
        if (!known) await RememberAsync(q, list, t.Id, series.ItemId, t.Title, ct);
        return true;
    }

    /// <summary>The occurrence was ticked at Google: one completion for its day, and the item waits for the next.</summary>
    public static async Task CompleteAsync(Q q, Guid user, Guid item, GoogleTask t, TimeZoneInfo zone, CancellationToken ct)
    {
        var at = t.CompletedAt ?? t.Updated;
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        // the same day is not counted twice (ticked here and at Google)
        await q.ExecAsync("""
            insert into completion (id, item_id, done_by, done_on, done_at, due_on, source)
            select $1, $2, $3, $4, $5, $6, 'google' where not exists (select 1 from completion where item_id = $2 and due_on >= $6)
            """, ct, Base.Core.Ids.New(), item, user, day, at, t.Due ?? day);
        await q.ExecAsync("update item set version = version + 1, updated_at = now() where id = $1", ct, item);
    }

    /// <summary>After a pull: every title of the list with a steady series and no answer is asked about (once); one that no longer holds is taken back.</summary>
    public static async Task DetectAsync(Q q, Guid user, Guid list, CancellationToken ct)
    {
        var rows = await q.QueryAsync("""
            select distinct on (t.item_id) t.title_key, i.title, i.due_on, i.due_time, i.state = 'done' or exists (select 1 from completion c where c.item_id = i.id), i.state <> 'dropped'
            from google_series_task t join item i on i.id = t.item_id
            where t.list_id = $1 and i.due_on is not null and i.rule_kind is null and i.deleted_at is null and i.parent_id is null
              and not exists (select 1 from google_series s where s.list_id = t.list_id and s.title_key = t.title_key and s.answer is not null)
            order by t.item_id, t.id
            """, r => (Key: r.GetString(0), Title: r.GetString(1), Due: r.GetFieldValue<DateOnly>(2), Time: r.IsDBNull(3) ? (TimeOnly?)null : r.GetFieldValue<TimeOnly>(3), Done: r.GetBoolean(4), There: r.GetBoolean(5)), ct, list);
        await q.ExecAsync("delete from google_series where list_id = $1 and answer is null", ct, list);
        // one removed without ever being done is no occurrence
        foreach (var group in rows.Where(r => r.Done || r.There).GroupBy(r => r.Key))
        {
            if (Series.Of([.. group.Select(r => new Series.Occurrence(r.Due, r.Time, r.Done))]) is not { } found) continue;
            await q.ExecAsync("insert into google_series (user_id, list_id, title_key, title, n, unit, next_due) values ($1, $2, $3, $4, $5, $6, $7) on conflict do nothing",
                ct, user, list, group.Key, group.OrderByDescending(r => r.Due).First().Title, (short)found.N, found.Unit, found.Next);
        }
    }
}
