using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Item">An overdue item, as "Aufräumen" lists it.</param>
/// <param name="What">"today", "monday" (the next Monday after today), "noday" (no day and no time; not for a repeating item) or "done" (ticked off today).</param>
public sealed record TidyChoice(Guid Item, string What);

/// <param name="Run">Made by the caller (a UUID): one tidy of one person; every act of it carries the same.</param>
/// <param name="Act">The number of this act in the run, from 1, a new one for every act. The same run and act sent twice changes nothing twice.</param>
/// <param name="Items">What becomes of which item, at most <see cref="Tidy.Max"/>.</param>
public sealed record TidyInput(Guid Run, int Act, TidyChoice[] Items)
{
    public static readonly string[] Whats = ["today", "monday", "noday", "done"];
}

/// <param name="Changed">How many items the act changed.</param>
/// <param name="LeftAlone">How many it did not touch: gone, not seen, no longer open or overdue, or a repeating one with "noday".</param>
/// <param name="Google">How many of the changed ones go to Google.</param>
public sealed record TidyApplied(int Act, int Changed, int LeftAlone, int Google);

/// <summary>
/// One act of "Aufräumen" on many overdue items, in one transaction and able to be taken back (<see cref="UndoTidy"/>). "today" and "monday" go through <see cref="ItemDay.MoveAsync"/>, "done" through <see cref="Items.TickAsync"/> (a completion, never a delete),
/// "noday" clears day and time. An item that cannot take its choice is left alone and counted; it never stops the others. Runs whose last act was before yesterday (the person's day) are removed when a new one starts.
/// </summary>
[Tool]
public sealed class ApplyTidy(Zones zones, TimeProvider time) : ToolWrite<TidyInput, TidyApplied>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override Error? Validate(TidyInput input)
    {
        var v = new Validator();
        if (input.Run == Guid.Empty) v.Fail("run", Validator.Required);
        if (input.Act is < 1 or > 1_000_000) v.Fail("act", Validator.OutOfRange);
        if (input.Items is not { Length: > 0 }) v.Fail("items", Validator.Required);
        else if (input.Items.Length > Tidy.Max) v.Fail("items", Validator.OutOfRange);
        else if (input.Items.Any(x => x is null || Array.IndexOf(TidyInput.Whats, x.What) < 0)) v.Fail("items", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<TidyApplied>> Write(Call<TidyInput> c)
    {
        var now = time.GetUtcNow();
        var run = c.In.Run;
        var choices = c.In.Items.DistinctBy(x => x.Item).ToDictionary(x => x.Item, x => x.What);
        var ids = choices.Keys.ToArray();
        // the run is the person's own; its row is locked, so the same act posted twice at once is done once
        var started = await c.Tx.ExecAsync("insert into tidy_run (id, user_id, started_at, last_at) values ($1, $2, $3, $3) on conflict (id) do nothing", c.Ct, run, c.UserId, now);
        if ((await c.Tx.QueryAsync("select 1 from tidy_run where id = $1 and user_id = $2 for update", r => 1, c.Ct, run, c.UserId)).Count == 0) return Error.NotFound();
        if (started == 1) await c.Tx.ExecAsync("delete from tidy_run where user_id = $2 and last_at < $1", c.Ct, Days.StartOf(Days.Today(zones, c.Caller, time).AddDays(-1), zones.For(c.Caller)), c.UserId);
        await c.Tx.ExecAsync("update tidy_run set last_at = $2 where id = $1", c.Ct, run, now);
        var before = await c.Tx.QueryAsync("select item_id from tidy_step where run_id = $1 and act = $2", r => r.GetGuid(0), c.Ct, run, c.In.Act);
        if (before.Count > 0)
            return new TidyApplied(c.In.Act, before.Count, Math.Max(0, ids.Length - before.Count), await Tidy.GoogleCountAsync(c.Tx, c.UserId, [.. before], c.Ct));

        var today = Days.Today(zones, c.Caller, time);
        var monday = TidyBlocks.NextMonday(today);
        await c.Tx.ExecAsync($"select 1 from item i where {Visible.Item} and {Tidy.Candidates} and i.id = any($2) order by i.id for update", c.Ct, c.UserId, ids);
        var rows = await c.Tx.QueryAsync($"select {ItemSql.Columns} from item i {ItemSql.CallerJoins} where {Visible.Item} and {Tidy.Candidates} and i.id = any($2) order by i.id", ItemSql.Read, c.Ct, c.UserId, ids);
        var take = rows.Where(i => TodayPlan.Due(i) is { } due && due < today && !(choices[i.Id] == "noday" && i.Rule is not null)).Select(i => i.Id).ToArray();
        var whats = take.Select(id => choices[id]).ToArray();
        var completions = whats.Select(w => w == "done" ? Ids.New() : (Guid?)null).ToArray();
        // what each item was, written before it changes; every act raises the version by one
        await c.Tx.ExecAsync("""
            insert into tidy_step (run_id, act, item_id, what, due_on, starts_on, not_before, due_time, completion_id, after_version)
            select $1, $2, i.id, x.what, i.due_on, i.starts_on, i.not_before, i.due_time, x.completion, i.version + 1
            from unnest($3::uuid[], $4::text[], $5::uuid[]) x(id, what, completion) join item i on i.id = x.id
            """, c.Ct, run, c.In.Act, take, whats, completions);

        Guid[] Of(string what) => take.Where(id => choices[id] == what).ToArray();
        if (Of("today") is { Length: > 0 } toToday) await ItemDay.MoveAsync(c.Tx, c.UserId, toToday, today, c.Ct);
        if (Of("monday") is { Length: > 0 } toMonday) await ItemDay.MoveAsync(c.Tx, c.UserId, toMonday, monday, c.Ct);
        if (Of("noday") is { Length: > 0 } noDay)
            await c.Tx.ExecAsync($"update item i set due_on = null, due_time = null, version = i.version + 1, updated_at = now() where {Visible.Item} and i.id = any($2)", c.Ct, c.UserId, noDay);
        var changed = take.ToHashSet();
        var zone = zones.For(c.Caller);
        for (var k = 0; k < take.Length; k++)
        {
            if (completions[k] is not { } completion) continue;
            if (await Items.TickAsync(c.Tx, c.UserId, zone, today, now, take[k], completion, null, c.Ct) is null) continue;
            await c.Tx.ExecAsync("delete from tidy_step where run_id = $1 and act = $2 and item_id = $3", c.Ct, run, c.In.Act, take[k]);
            changed.Remove(take[k]);
        }
        var google = await Tidy.GoogleCountAsync(c.Tx, c.UserId, [.. changed], c.Ct);
        if (google > 0) await Tidy.SyncSoonAsync(c.Tx, c.UserId, now, c.Ct);
        return new TidyApplied(c.In.Act, changed.Count, ids.Length - changed.Count, google);
    }
}
