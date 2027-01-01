using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;
using Todo.Services;

namespace Todo.Google;

/// <summary>A question about a repeat of Google's own, or an answer of the last day that can still be taken back. <see cref="Items"/> are the tasks it was made of.</summary>
public sealed record SeriesAsk(Guid List, string Key, string Title, int N, string Unit, DateOnly Next, string? Answer, Guid[] Items);

/// <param name="Answer">"yes", "no" or "undo".</param>
/// <param name="Items">What the question showed; a yes checks them again.</param>
public sealed record SeriesAnswer(Guid List, string Key, string Answer, Guid[]? Items = null);

/// <summary>
/// "Kommt jeden Montag. Als Wiederholung führen?" (docs/GOOGLE-SYNC.md). Only this yes makes a series. Yes: one item carries the rhythm and the history of the earlier ones, the task that is open at Google is its occurrence, on its day.
/// No: never asked again for this title in this list. Undo puts back what was; what was ticked or came since stays as items of their own. The sync is told nothing (<c>todo.sync</c>): no task at Google is deleted, made or moved.
/// The result is "changed" when what was asked about is no longer so: then it is asked anew.
/// </summary>
[NoTool("the person answers a question on the list")]
public sealed class AnswerSeries : Service<SeriesAnswer, string>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    private sealed record Row(Guid? ItemId, string? Answer, int N, string Unit, string? Undo);

    protected override async ValueTask<Result<string>> Run(Call<SeriesAnswer> c)
    {
        var (list, key, answer, shown) = c.In;
        var found = await c.Tx.QueryAsync("select item_id, answer, n, unit, undo::text from google_series where user_id = $1 and list_id = $2 and title_key = $3 for update",
            r => new Row(r.IsDBNull(0) ? null : r.GetGuid(0), r.TextOrNull(1), r.GetInt16(2), r.GetString(3), r.TextOrNull(4)), c.Ct, c.UserId, list, key);
        // answered and gone in another window: the press ends on the list like any other
        if (found.Count == 0) return "";
        var row = found[0];
        await c.Tx.ExecAsync("select set_config('todo.sync', 'on', true)", c.Ct);
        const string Where = " where list_id = $1 and title_key = $2";
        if (answer == "undo")
        {
            await UndoAsync(c, row, Where);
            return "";
        }
        if (row.Answer is not null) return "";                           // answered already: the same press twice
        if (answer == "no")
        {
            await c.Tx.ExecAsync("update google_series set answer = 'no', answered_at = now()" + Where, c.Ct, list, key);
            return "";
        }

        var rows = await c.Tx.QueryAsync(SeriesSync.CandidateSql, SeriesSync.ReadCandidate, c.Ct, list);
        var now = SeriesSync.Find(rows.Where(r => r.Key == key)).FirstOrDefault();
        // what was shown and what is there must be the same, else it is asked anew
        if (now.Items is null || now.Found.N != row.N || now.Found.Unit != row.Unit || shown is null || !now.Items.ToHashSet().SetEquals(shown))
        {
            await c.Tx.ExecAsync("delete from google_series" + Where, c.Ct, list, key);
            if (now.Items is not null) await c.Tx.ExecAsync(SeriesSync.AskSql, c.Ct, c.UserId, list, key, now.Title, (short)now.Found.N, now.Found.Unit, now.Found.Next, now.Items);
            return "changed";
        }
        var seen = rows.Where(r => now.Items.Contains(r.Item)).ToArray();
        var open = seen.FirstOrDefault(s => !s.Done);
        var one = open ?? seen.OrderByDescending(s => s.Due).First();
        var others = seen.Where(s => s.Item != one.Item).Select(s => s.Item).ToArray();
        // the open task at Google keeps its day
        var next = open?.Due ?? now.Found.Next;
        var all = others.Append(one.Item).ToArray();
        // what was, for the undo
        var undo = (await c.Tx.QueryAsync("""
            select jsonb_build_object(
              'item', (select to_jsonb(i) from item i where id = $1),
              'others', coalesce((select jsonb_agg(jsonb_build_object('id', id, 'state', state)) from item where id = any($2)), '[]'),
              'completions', coalesce((select jsonb_agg(jsonb_build_object('id', id, 'item_id', item_id, 'source', source, 'due_on', due_on)) from completion where item_id = any($3)), '[]'),
              'closed', coalesce((select jsonb_agg(item_id) from google_link where item_id = any($2) and closed_at is null), '[]'),
              'link', (select to_jsonb(l) from google_link l where l.item_id = $1))::text
            """, r => r.GetString(0), c.Ct, one.Item, others, all))[0];
        await c.Tx.ExecAsync("""
            update completion k set due_on = coalesce(k.due_on, i.due_on), source = 'series', item_id = $1
            from item i where i.id = k.item_id and k.item_id = any($2)
            """, c.Ct, one.Item, all);
        await c.Tx.ExecAsync("update google_link set closed_at = now() where item_id = any($1) and closed_at is null", c.Ct, others);
        await c.Tx.ExecAsync("update item set state = 'dropped', version = version + 1, updated_at = now() where id = any($1)", c.Ct, others);
        await c.Tx.ExecAsync("update item set state = 'open', rule_kind = 'every', rule_n = $2, rule_unit = $3, rule_days = 0, starts_on = $4, due_on = null, due_time = null, version = version + 1 where id = $1",
            c.Ct, one.Item, (short)row.N, row.Unit, next);
        // the task of a done one is over: nothing is written to it again
        if (open is null)
        {
            await c.Tx.ExecAsync("delete from google_link where item_id = $1", c.Ct, one.Item);
        }
        await c.Tx.ExecAsync("delete from google_outbox where item_id = any($1) and op = 'upsert'", c.Ct, all);
        await c.Tx.ExecAsync("update google_series set answer = 'yes', answered_at = now(), item_id = $3, next_due = $4, undo = $5::jsonb" + Where, c.Ct, list, key, one.Item, next, undo);
        return "";
    }

    private static async Task UndoAsync(Call<SeriesAnswer> c, Row row, string where)
    {
        var (list, key, _, _) = c.In;
        if (row.Answer == "yes" && row.Undo is { } undo && row.ItemId is { } item)
        {
            // a task that was linked after the yes becomes an item of its own, on the day it has
            var later = await c.Tx.QueryAsync("""
                select l.google_id from google_link l where l.item_id = $1 and l.google_id is distinct from ($2::jsonb -> 'link' ->> 'google_id')
                """, r => r.GetString(0), c.Ct, item, undo);
            if (later.Count > 0)
            {
                var own = Ids.New();
                await c.Tx.ExecAsync("""
                    insert into item (id, owner_id, area_id, title, note, due_on, state, created_by)
                    select $2, i.owner_id, i.area_id, i.title, i.note, s.next_due, 'open', i.owner_id from item i join google_series s on s.item_id = i.id where i.id = $1 limit 1
                    """, c.Ct, item, own);
                await c.Tx.ExecAsync("update google_link set item_id = $2 where item_id = $1", c.Ct, item, own);
            }
            // what was ticked since stays: the day the open one had is its own tick, any other is an item of its own
            var ticked = await c.Tx.QueryAsync("""
                select k.id, k.due_on is not distinct from ($2::jsonb -> 'item' ->> 'starts_on')::date or k.due_on is not distinct from ($2::jsonb -> 'item' ->> 'due_on')::date
                from completion k where k.item_id = $1 and k.id not in (select (x ->> 'id')::uuid from jsonb_array_elements($2::jsonb -> 'completions') x)
                """, r => (Id: r.GetGuid(0), Own: !r.IsDBNull(1) && r.GetBoolean(1)), c.Ct, item, undo);
            var ownTick = false;
            foreach (var (id, mine) in ticked)
            {
                if (mine && !ownTick) { ownTick = true; continue; }
                var done = Ids.New();
                await c.Tx.ExecAsync("""
                    insert into item (id, owner_id, area_id, title, note, due_on, state, created_by)
                    select $2, i.owner_id, i.area_id, i.title, i.note, k.due_on, 'done', i.owner_id from item i, completion k where i.id = $1 and k.id = $3
                    """, c.Ct, item, done, id);
                await c.Tx.ExecAsync("update completion set item_id = $2 where id = $1", c.Ct, id, done);
            }
            await c.Tx.ExecAsync("""
                update completion k set item_id = u.item_id, source = u.source, due_on = u.due_on
                from jsonb_to_recordset($1::jsonb -> 'completions') u(id uuid, item_id uuid, source text, due_on date) where k.id = u.id
                """, c.Ct, undo);
            // a title or note that came since stays in the history
            await c.Tx.ExecAsync("""
                insert into item_kept_text (item_id, title, note) select id, title, note from item
                where id = $1 and (title is distinct from ($2::jsonb -> 'item' ->> 'title') or note is distinct from ($2::jsonb -> 'item' ->> 'note'))
                """, c.Ct, item, undo);
            await c.Tx.ExecAsync("""
                update item set title = u.title, note = u.note, state = case when $3 then 'done' else u.state end, due_on = u.due_on, due_time = u.due_time,
                    rule_kind = u.rule_kind, rule_n = u.rule_n, rule_unit = u.rule_unit, rule_days = u.rule_days, starts_on = u.starts_on, version = item.version + 1, updated_at = now()
                from jsonb_populate_record(null::item, $2::jsonb -> 'item') u where item.id = $1
                """, c.Ct, item, undo, ownTick);
            await c.Tx.ExecAsync("update item set state = u.state, version = item.version + 1, updated_at = now() from jsonb_to_recordset($1::jsonb -> 'others') u(id uuid, state text) where item.id = u.id", c.Ct, undo);
            await c.Tx.ExecAsync("update google_link set closed_at = null where item_id in (select v::uuid from jsonb_array_elements_text($1::jsonb -> 'closed') v)", c.Ct, undo);
            // the link it had, unless its task was ticked since
            if (!ownTick)
            {
                await c.Tx.ExecAsync("delete from google_link where item_id = $1", c.Ct, item);
                await c.Tx.ExecAsync("insert into google_link select * from jsonb_populate_record(null::google_link, $1::jsonb -> 'link') where $1::jsonb ->> 'link' is not null on conflict do nothing", c.Ct, undo);
            }
        }
        await c.Tx.ExecAsync("update google_series set answer = null, answered_at = null, item_id = null, undo = null" + where, c.Ct, list, key);
    }
}
