using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <summary>The person's own tasks from Google that a routine could replace, and what may stand against asking.</summary>
internal static class RoutineRows
{
    public static async ValueTask<RoutineFound[]> FindAsync(ISqlRead sql, Guid user, CancellationToken ct)
    {
        // own, single, plain tasks that travel with Google (open and done ones): the day is the task's, else the day it was done
        var rows = await sql.QueryAsync($"""
            select i.id, i.title, coalesce(i.due_on, (select max(k.done_on) from completion k where k.item_id = i.id)), i.state = 'open'
            from item i
            where {Visible.Item} and i.owner_id = $1 and i.parent_id is null and i.holds is null and i.rule_kind is null and i.state in ('open', 'done')
              and exists (select 1 from google_link g where g.item_id = i.id and g.user_id = $1)
            order by i.created_at desc limit 2000
            """, r => r.IsDBNull(2) ? null : new Occurrence(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetBoolean(3)), ct, user);
        var all = Routines.Find(rows.OfType<Occurrence>());
        if (all.Length == 0) return all;
        var not = (await sql.QueryAsync("select title from routine_no where user_id = $1", r => r.GetString(0), ct, user)).ToHashSet(StringComparer.Ordinal);
        // a routine of that name is there already
        foreach (var title in await sql.QueryAsync($"select i.title from item i where {Visible.Item} and i.rule_kind is not null and i.state = 'open'", r => r.GetString(0), ct, user)) not.Add(Routines.Key(title));
        return [.. all.Where(f => !not.Contains(f.Key))];
    }
}

/// <summary>What the list asks: "shall this become a routine?".</summary>
[NoTool("a question of the page; an AI makes a routine with add_item")]
public sealed class ReadRoutineAsks : Service<None, RoutineFound[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<RoutineFound[]>> Run(Call<None> c) => await RoutineRows.FindAsync(c.Sql, c.UserId, c.Ct);
}

/// <param name="Key">The title asked about (<see cref="Routines.Key"/>).</param>
/// <param name="Answer">"yes", "no", or "none": no to everything asked now.</param>
public sealed record RoutineAnswer(string Key, string Answer);

/// <summary>What a "yes" made, for its Undo. <see cref="Item"/>: the routine; <see cref="Day"/>: the day the task had before (null: the routine is new); <see cref="At"/>: when the other open ones went into the bin.</summary>
public sealed record RoutineMade(Guid Item, int Version, DateOnly? Day, DateTimeOffset At);

/// <summary>
/// The answer. Nothing changes without a "yes": then the newest open task of that title comes back by the rhythm (none is open: a new one), the other open ones go into the bin, and what is done stays as the history.
/// A "no" is remembered.
/// </summary>
[NoTool("the page's question; an AI makes a routine with add_item")]
public sealed class AnswerRoutine(Zones zones, TimeProvider time) : Service<RoutineAnswer, RoutineMade?>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<RoutineMade?>> Run(Call<RoutineAnswer> c)
    {
        var asked = await RoutineRows.FindAsync(c.Tx, c.UserId, c.Ct);
        if (c.In.Answer is "no" or "none")
        {
            foreach (var key in c.In.Answer == "no" ? [c.In.Key] : asked.Select(f => f.Key))
                await c.Tx.ExecAsync("insert into routine_no (user_id, title) values ($1, $2) on conflict do nothing", c.Ct, c.UserId, key);
            return (RoutineMade?)null;
        }
        if (c.In.Answer != "yes" || asked.FirstOrDefault(f => f.Key == c.In.Key) is not { } found) return Error.NotFound();
        var rows = await c.Tx.QueryAsync($"""
            select i.id, i.title, i.due_on, i.area_id from item i
            where {Visible.Item} and i.owner_id = $1 and i.parent_id is null and i.holds is null and i.rule_kind is null and i.state = 'open'
              and exists (select 1 from google_link g where g.item_id = i.id and g.user_id = $1)
            order by i.due_on desc nulls last, i.created_at desc for update of i
            """, r => (Id: r.GetGuid(0), Title: r.GetString(1), Due: r.IsDBNull(2) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(2), Area: r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3)), c.Ct, c.UserId);
        var same = rows.Where(r => Routines.Key(r.Title) == found.Key).ToList();
        var start = Routines.Start(found.Last, found.N, found.Unit, Days.Today(zones, c.Caller, time));
        var at = Items.Moment(time);
        Guid keeper;
        DateOnly? had = null;
        if (same.Count > 0)
        {
            keeper = same[0].Id;
            had = same[0].Due ?? found.Last;
            await c.Tx.ExecAsync("update item set rule_kind = 'every', rule_n = $2, rule_unit = $3, rule_days = 0, starts_on = $4, due_on = null, version = version + 1, updated_at = now() where id = $1", c.Ct, keeper, found.N, found.Unit, start);
            await Items.BinAsync(c.Tx, c.UserId, [.. same.Skip(1).Select(r => r.Id)], null, at, c.Ct);
        }
        else
        {
            keeper = Ids.New();
            // the area of the newest one, so the routine stands where the tasks stood (and goes to Google as they did)
            await c.Tx.ExecAsync($"""
                insert into item (id, owner_id, area_id, title, rule_kind, rule_n, rule_unit, rule_days, starts_on, created_by)
                values ($2, $1, (select i.area_id from item i where {Visible.Item} and i.owner_id = $1 and i.title = $3 order by i.created_at desc limit 1), $3, 'every', $4, $5, 0, $6, $1)
                """, c.Ct, c.UserId, keeper, found.Title, found.N, found.Unit, start);
        }
        var version = (await c.Tx.QueryAsync("select version from item where id = $1", r => r.GetInt32(0), c.Ct, keeper))[0];
        return new RoutineMade(keeper, version, had, at);
    }
}

/// <summary>Takes a "yes" back: the task is a task again (a new routine goes into the bin) and the binned ones come back. A routine that changed since stays.</summary>
[NoTool("the Undo of the page's notice")]
public sealed class UndoRoutine(TimeProvider time) : Service<RoutineMade, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<RoutineMade> c)
    {
        var mine = await c.Tx.QueryAsync($"select i.version from item i where {Visible.Item} and i.owner_id = $1 and i.id = $2 and i.rule_kind is not null for update of i", r => r.GetInt32(0), c.Ct, c.UserId, c.In.Item);
        if (mine.Count == 0 || mine[0] != c.In.Version) return Error.Conflict("item.changed", "The item changed meanwhile.");
        if (c.In.Day is { } day)
            await c.Tx.ExecAsync("update item set rule_kind = null, rule_n = null, rule_unit = null, rule_days = null, starts_on = null, due_on = $2, version = version + 1, updated_at = now() where id = $1", c.Ct, c.In.Item, day);
        else await Items.BinAsync(c.Tx, c.UserId, [c.In.Item], null, Items.Moment(time), c.Ct);
        await Items.UnbinAsync(c.Tx, c.UserId, null, c.In.At, time.GetUtcNow(), c.Ct);
        return new None();
    }
}
