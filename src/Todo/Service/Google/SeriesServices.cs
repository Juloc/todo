using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;
using Todo.Services;

namespace Todo.Google;

/// <summary>A question about a repeat of Google's own, or an answer of the last day that can still be taken back.</summary>
public sealed record SeriesAsk(Guid List, string Key, string Title, int N, string Unit, DateOnly Next, string? Answer);

/// <param name="Answer">"yes", "no" or "undo".</param>
public sealed record SeriesAnswer(Guid List, string Key, string Answer);

/// <summary>
/// "Kommt jeden Montag. Als Wiederholung führen?" (docs/GOOGLE-SYNC.md). Yes: one item carries the rhythm and the history of the earlier ones, the task that is open at Google is its occurrence. No: never asked again for this title in this list.
/// Undo puts back what was, as long as the item was not ticked since. The sync is told nothing (<c>todo.sync</c>): no task at Google is deleted or made.
/// </summary>
[NoTool("the person answers a question on the list")]
public sealed class AnswerSeries : Service<SeriesAnswer, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    private sealed record Row(Guid? ItemId, string? Answer, int N, string Unit, DateOnly Next, string? Undo, DateTimeOffset? At);
    private sealed record Seen(Guid Id, bool Done, DateOnly Due);

    protected override async ValueTask<Result<None>> Run(Call<SeriesAnswer> c)
    {
        var (list, key, answer) = c.In;
        var found = await c.Tx.QueryAsync("select item_id, answer, n, unit, next_due, undo::text, answered_at from google_series where user_id = $1 and list_id = $2 and title_key = $3 for update",
            r => new Row(r.IsDBNull(0) ? null : r.GetGuid(0), r.TextOrNull(1), r.GetInt16(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.TextOrNull(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6)), c.Ct, c.UserId, list, key);
        // answered and gone in another window: the press ends on the list like any other
        if (found.Count == 0) return default(None);
        var row = found[0];
        await c.Tx.ExecAsync("select set_config('todo.sync', 'on', true)", c.Ct);
        const string Where = " where list_id = $1 and title_key = $2";
        if (answer == "undo") return await UndoAsync(c, row, Where);
        if (row.Answer is not null) return default(None);                    // answered already: the same press twice
        if (answer == "no")
        {
            await c.Tx.ExecAsync("update google_series set answer = 'no', answered_at = now()" + Where, c.Ct, list, key);
            return default(None);
        }

        var seen = await c.Tx.QueryAsync("""
            select distinct i.id, i.state = 'done' or exists (select 1 from completion k where k.item_id = i.id), i.due_on
            from google_series_task t join item i on i.id = t.item_id
            where t.list_id = $1 and t.title_key = $2 and i.owner_id = $3 and i.due_on is not null and i.rule_kind is null and i.deleted_at is null and (i.state <> 'dropped' or exists (select 1 from completion k where k.item_id = i.id))
            """, r => new Seen(r.GetGuid(0), r.GetBoolean(1), r.GetFieldValue<DateOnly>(2)), c.Ct, list, key, c.UserId);
        var open = seen.Where(s => !s.Done).ToArray();
        // what the question was about is gone or no longer one series: the question goes, nothing else changes
        if (seen.Count == 0 || open.Length > 1)
        {
            await c.Tx.ExecAsync("delete from google_series" + Where, c.Ct, list, key);
            return default(None);
        }
        var one = open.Length == 1 ? open[0] : seen.OrderByDescending(s => s.Due).First();
        var others = seen.Where(s => s.Id != one.Id).Select(s => s.Id).ToArray();
        // what was, for the undo
        var undo = (await c.Tx.QueryAsync("""
            select jsonb_build_object(
              'item', (select jsonb_build_object('id', id, 'state', state, 'due_on', due_on) from item where id = $1),
              'others', coalesce((select jsonb_agg(jsonb_build_object('id', id, 'state', state)) from item where id = any($2)), '[]'),
              'completions', coalesce((select jsonb_agg(jsonb_build_object('id', id, 'item_id', item_id)) from completion where item_id = any($2)), '[]'),
              'closed', coalesce((select jsonb_agg(item_id) from google_link where item_id = any($2) and closed_at is null), '[]'),
              'link', (select to_jsonb(l) from google_link l where l.item_id = $1 and $3))::text
            """, r => r.GetString(0), c.Ct, one.Id, others, one.Done))[0];
        await c.Tx.ExecAsync("update completion set item_id = $1 where item_id = any($2)", c.Ct, one.Id, others);
        await c.Tx.ExecAsync("update google_link set closed_at = now() where item_id = any($1) and closed_at is null", c.Ct, others);
        await c.Tx.ExecAsync("update item set state = 'dropped', version = version + 1, updated_at = now() where id = any($1)", c.Ct, others);
        await c.Tx.ExecAsync("update item set state = 'open', rule_kind = 'every', rule_n = $2, rule_unit = $3, rule_days = 0, starts_on = $4, due_on = null, version = version + 1, updated_at = now() where id = $1",
            c.Ct, one.Id, (short)row.N, row.Unit, row.Next);
        // the task of a done one is over: nothing is written to it again
        if (one.Done)
        {
            await c.Tx.ExecAsync("delete from google_link where item_id = $1", c.Ct, one.Id);
            await c.Tx.ExecAsync("delete from google_outbox where item_id = $1 and op = 'upsert'", c.Ct, one.Id);
        }
        await c.Tx.ExecAsync("update google_series set answer = 'yes', answered_at = now(), item_id = $3, undo = $4::jsonb" + Where, c.Ct, list, key, one.Id, undo);
        return default(None);
    }

    private static async ValueTask<Result<None>> UndoAsync(Call<SeriesAnswer> c, Row row, string where)
    {
        var (list, key, _) = c.In;
        if (row.Answer == "yes" && row.Undo is { } undo && row.ItemId is { } item)
        {
            if ((await c.Tx.QueryAsync("select 1 from completion where item_id = $1 and entered_at > $2", r => 1, c.Ct, item, row.At!.Value)).Count > 0)
                return new Error(ErrorKind.Conflict, "series_ticked", "It was ticked since; the repeat stays.");
            await c.Tx.ExecAsync("update item set state = u.state, due_on = u.due_on, rule_kind = null, rule_n = null, rule_unit = null, rule_days = null, starts_on = null, version = item.version + 1, updated_at = now() from jsonb_to_record($2::jsonb -> 'item') u(state text, due_on date) where item.id = $1", c.Ct, item, undo);
            await c.Tx.ExecAsync("update item set state = u.state, version = item.version + 1, updated_at = now() from jsonb_to_recordset($1::jsonb -> 'others') u(id uuid, state text) where item.id = u.id", c.Ct, undo);
            await c.Tx.ExecAsync("update completion set item_id = u.item_id from jsonb_to_recordset($1::jsonb -> 'completions') u(id uuid, item_id uuid) where completion.id = u.id", c.Ct, undo);
            await c.Tx.ExecAsync("update google_link set closed_at = null where item_id in (select v::uuid from jsonb_array_elements_text($1::jsonb -> 'closed') v)", c.Ct, undo);
            await c.Tx.ExecAsync("insert into google_link select * from jsonb_populate_record(null::google_link, $1::jsonb -> 'link') where $1::jsonb ->> 'link' is not null on conflict do nothing", c.Ct, undo);
        }
        await c.Tx.ExecAsync("update google_series set answer = null, answered_at = null, item_id = null, undo = null" + where, c.Ct, list, key);
        return default(None);
    }
}

/// <summary>A repeat set by hand on an item that came from Google: Google brings it again too, so it is the same series (no second task). True: it was taken as one.</summary>
[NoTool("part of saving the task window")]
public sealed class MarkSeries : Service<Guid, bool>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override async ValueTask<Result<bool>> Run(Call<Guid> c) =>
        await c.Tx.ExecAsync($"""
            insert into google_series (user_id, list_id, title_key, title, answer, answered_at, item_id, n, unit, next_due, undo)
            select l.user_id, l.list_id, upper(regexp_replace(btrim(i.title), '\s+', ' ', 'g')), i.title, 'yes', now(), i.id, coalesce(i.rule_n, 1), case when i.rule_kind = 'weekdays' then 'week' else i.rule_unit end, i.starts_on, null
            from google_link l join item i on i.id = l.item_id
            where i.id = $2 and i.owner_id = $1 and l.closed_at is null and i.rule_kind is not null
              and not exists (select 1 from google_series s where s.item_id = i.id and s.answer = 'yes')
            on conflict (list_id, title_key) do update set answer = 'yes', answered_at = now(), item_id = excluded.item_id, n = excluded.n, unit = excluded.unit, next_due = excluded.next_due
            """, c.Ct, c.UserId, c.In) > 0;
}
