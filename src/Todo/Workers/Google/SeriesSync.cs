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
    /// A task with no link, before an item is made of it. True: the series took it (or it is an old occurrence of it), nothing new is made. It is taken only when the item is still this person's, private, open, in the area of that list and
    /// without a task of its own, and the task's day is near the expected one; else it arrives as a task of its own. Taking sends nothing: the item takes Google's title, note and day, its own title and note stay in its history.
    /// </summary>
    public static async Task<bool> TakeAsync(Q q, Guid user, Guid list, GoogleTask t, TimeZoneInfo zone, CancellationToken ct)
    {
        var series = await q.FirstAsync("""
            select s.list_id, s.title_key, s.item_id, s.next_due from google_series s
            join item i on i.id = s.item_id and i.owner_id = s.user_id and i.state = 'open' and i.deleted_at is null and i.rule_kind is not null and i.parent_id is null
            join google_list gl on gl.id = s.list_id and gl.area_id = i.area_id
            where s.list_id = $1 and s.title_key = $2 and s.answer = 'yes' for update of s
            """, Read, ct, list, Series.Key(t.Title));
        if (series is null) return false;
        var known = (await q.QueryAsync("select 1 from google_series_task where list_id = $1 and google_id = $2", r => 1, ct, list, t.Id)).Count > 0;
        // what was ticked stays ticked, never a second time
        if (known && t.Completed) return true;
        if ((await q.QueryAsync("select 1 from google_link where item_id = $1", r => 1, ct, series.ItemId)).Count > 0) return false;
        if (t.Due is not { } due || await ItemSnapshot.LoadAsync(q, series.ItemId, ct, forUpdate: true) is not { Due: { } expected } item) return false;
        var rule = item.Row.Rule!;
        if (Math.Abs(due.DayNumber - expected.DayNumber) > Series.Half(rule.N, rule.Unit)) return false;
        if (t.Completed)
        {
            await CompleteAsync(q, user, series.ItemId, t, zone, ct);
            await RememberAsync(q, list, t.Id, series.ItemId, t.Title, ct);
            await LogAsync(q, user, "completed task seen first", ct);
            return true;
        }
        // a day that is ticked already, or before: not the next one
        if (item.Row.LastDueOn >= due || item.Row.LastDoneOn >= due) return false;
        await TakeTextAsync(q, item, t.Title, t.Notes, ct);
        await q.ExecAsync("update item set starts_on = $2, version = version + 1, updated_at = $3 where id = $1", ct, series.ItemId, due, t.Updated);
        await q.ExecAsync("update google_series set next_due = $3 where list_id = $1 and title_key = $2", ct, list, series.TitleKey, due);
        await q.ExecAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash, google_updated, title_hash, note_hash) values ($1, $2, $3, $4, $5, $6, $7, $8)",
            ct, series.ItemId, user, list, t.Id, t.Fields.Fingerprint(), t.Updated, TaskJson.TextHash(t.Title), TaskJson.TextHash(t.Notes));
        await LogAsync(q, user, known ? "same id" : "new id", ct);
        if (!known) await RememberAsync(q, list, t.Id, series.ItemId, t.Title, ct);
        return true;
    }

    /// <summary>Google's title and note go into the item; what it held before stays in its history.</summary>
    public static async Task TakeTextAsync(Q q, ItemSnapshot item, string title, string note, CancellationToken ct)
    {
        if (title.Length == 0) title = item.Row.Title;
        if (title == item.Row.Title && note == item.Note) return;
        await q.ExecAsync("insert into item_kept_text (item_id, title, note) values ($1, $2, $3)", ct, item.Row.Id, item.Row.Title, item.Note);
        await q.ExecAsync("update item set title = $2, note = $3, version = version + 1, updated_at = now() where id = $1", ct, item.Row.Id, title, note);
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

    /// <summary>
    /// What a series can be made of, per title: this person's own tasks of the list that are still there, top level, with their present title. One row per item.
    /// </summary>
    internal const string CandidateSql = """
        select distinct on (t.item_id) t.title_key, i.title, i.due_on, i.due_time, i.state = 'done' or exists (select 1 from completion c where c.item_id = i.id), i.state <> 'dropped', i.id
        from google_series_task t join item i on i.id = t.item_id join google_list gl on gl.id = t.list_id
        where t.list_id = $1 and i.owner_id = gl.user_id and i.area_id = gl.area_id and i.due_on is not null and i.rule_kind is null and i.deleted_at is null and i.parent_id is null
          and not exists (select 1 from google_series s where s.list_id = t.list_id and s.title_key = t.title_key and s.answer is not null)
        order by t.item_id, t.id
        """;

    internal sealed record Candidate(string Key, string Title, DateOnly Due, TimeOnly? Time, bool Done, bool There, Guid Item);

    internal static Candidate ReadCandidate(Npgsql.NpgsqlDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.IsDBNull(3) ? null : r.GetFieldValue<TimeOnly>(3), r.GetBoolean(4), r.GetBoolean(5), r.GetGuid(6));

    /// <summary>The series among the candidates of one list: its title, its rhythm and the items it is made of.</summary>
    internal static IEnumerable<(string Key, string Title, Series.Found Found, Guid[] Items)> Find(IEnumerable<Candidate> rows)
    {
        // one removed without ever being done is no occurrence; one renamed since is none of this title
        foreach (var group in rows.Where(r => (r.Done || r.There) && Series.Key(r.Title) == r.Key).GroupBy(r => r.Key))
        {
            var seen = group.ToArray();
            if (Series.Of([.. seen.Select(r => new Series.Occurrence(r.Due, r.Time, r.Done))]) is not { } found) continue;
            var items = seen.Where((_, i) => i != found.Left).ToArray();
            yield return (group.Key, items.OrderByDescending(r => r.Due).First().Title, found, [.. items.Select(r => r.Item)]);
        }
    }

    internal const string AskSql = "insert into google_series (user_id, list_id, title_key, title, n, unit, next_due, items) values ($1, $2, $3, $4, $5, $6, $7, $8) on conflict do nothing";

    /// <summary>After a pull: every title of the list with a steady series and no answer is asked about (once); one that no longer holds is taken back.</summary>
    public static async Task DetectAsync(Q q, Guid user, Guid list, CancellationToken ct)
    {
        var rows = await q.QueryAsync(CandidateSql, ReadCandidate, ct, list);
        await q.ExecAsync("delete from google_series where list_id = $1 and answer is null", ct, list);
        foreach (var (key, title, found, items) in Find(rows))
            await q.ExecAsync(AskSql, ct, user, list, key, title, (short)found.N, found.Unit, found.Next, items);
    }
}
