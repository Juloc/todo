using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Run">The run of <see cref="TidyInput.Run"/>.</param>
/// <param name="Act">One act of it, or null for the whole run.</param>
public sealed record TidyUndoInput(Guid Run, int? Act = null);

/// <param name="Undone">How many items went back.</param>
/// <param name="Left">How many stay as they are because something else changed them since (or they are gone, or no longer seen).</param>
/// <param name="Google">How many of those that went back go to Google.</param>
public sealed record TidyUndone(int Undone, int Left, int Google);

/// <summary>
/// Takes back an act of "Aufräumen", or the whole run, newest act first; only the person whose run it is. An item gets the day, start, "not before" and time it had (and title, area and repeat when the act changed them), a completion is taken back; only if nothing else changed the item since (its version is the one the act left).
/// Undoing a later act hands the version it made to the earlier act of the same item, so that one can still be taken back. The same undo twice does nothing more. Google follows through the triggers, as after every change.
/// </summary>
[Tool]
public sealed class UndoTidy(TimeProvider time) : ToolWrite<TidyUndoInput, TidyUndone>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<TidyUndone>> Write(Call<TidyUndoInput> c)
    {
        var now = time.GetUtcNow();
        var run = c.In.Run;
        if ((await c.Tx.QueryAsync("select 1 from tidy_run where id = $1 and user_id = $2 for update", r => 1, c.Ct, run, c.UserId)).Count == 0) return Error.NotFound();
        await c.Tx.ExecAsync("update tidy_run set last_at = $2 where id = $1", c.Ct, run, now);
        var acts = await c.Tx.QueryAsync("select distinct act from tidy_step where run_id = $1 and undone_at is null and ($2::int is null or act = $2) order by act desc", r => r.GetInt32(0), c.Ct, run, c.In.Act);
        var back = new HashSet<Guid>();
        foreach (var act in acts)
        {
            var steps = await c.Tx.QueryAsync($"""
                select t.item_id, t.completion_id from tidy_step t join item i on i.id = t.item_id
                where {Visible.Item} and t.run_id = $2 and t.act = $3 and t.undone_at is null and i.version = t.after_version order by i.id for update of i
                """, r => (Item: r.GetGuid(0), Completion: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1)), c.Ct, c.UserId, run, act);
            var moved = steps.Where(s => s.Completion is null).Select(s => s.Item).ToList();
            if (moved.Count > 0)
                await c.Tx.ExecAsync("""
                    update item i set due_on = t.due_on, starts_on = t.starts_on, not_before = t.not_before, due_time = t.due_time, version = i.version + 1, updated_at = now()
                    from tidy_step t where t.item_id = i.id and t.run_id = $1 and t.act = $2 and i.id = any($3) and t.was is null
                    """, c.Ct, run, act, moved.ToArray());
            var done = new List<Guid>();
            foreach (var (item, completion) in steps)
            {
                if (completion is not { } made || await Items.TakeCompletionAsync(c.Tx, c.UserId, made, c.Ct) is null) continue;
                // a task that was open before the act is open again, also when it has older completions (an item that was a chore once)
                await c.Tx.ExecAsync("update item set state = 'open' where id = $1 and rule_kind is null and state = 'done'", c.Ct, item);
                done.Add(item);
            }
            Guid[] reverted = [.. moved, .. done];
            // what an edit changed goes back in one statement with the day: rule and day only fit together
            await c.Tx.ExecAsync("""
                update item i set title = t.was->>'title', area_id = (select a.id from area a where a.id = (t.was->>'area')::uuid), rule_kind = t.was->>'kind', rule_n = (t.was->>'n')::smallint,
                       rule_unit = t.was->>'unit', rule_days = (t.was->>'days')::smallint, starts_on = t.starts_on, due_on = t.due_on, not_before = t.not_before, due_time = t.due_time,
                       version = i.version + case when t.completion_id is null then 1 else 0 end, updated_at = now()
                from tidy_step t where t.item_id = i.id and t.run_id = $1 and t.act = $2 and i.id = any($3) and t.was is not null
                """, c.Ct, run, act, reverted);
            await c.Tx.ExecAsync("update tidy_step set undone_at = $4 where run_id = $1 and act = $2 and item_id = any($3)", c.Ct, run, act, reverted, now);
            await c.Tx.ExecAsync("""
                update tidy_step p set after_version = i.version from tidy_step t join item i on i.id = t.item_id
                where p.run_id = t.run_id and p.item_id = t.item_id and p.act < t.act and p.undone_at is null and p.after_version = coalesce(t.before_version, t.after_version - 1)
                  and t.run_id = $1 and t.act = $2 and t.item_id = any($3)
                """, c.Ct, run, act, reverted);
            back.UnionWith(reverted);
        }
        var left = (await c.Tx.QueryAsync("select count(distinct item_id)::int from tidy_step where run_id = $1 and undone_at is null and ($2::int is null or act = $2)", r => r.GetInt32(0), c.Ct, run, c.In.Act))[0];
        var google = await Tidy.GoogleCountAsync(c.Tx, c.UserId, [.. back], c.Ct);
        if (google > 0) await Tidy.SyncSoonAsync(c.Tx, c.UserId, now, c.Ct);
        return new TidyUndone(back.Count, left, google);
    }
}
