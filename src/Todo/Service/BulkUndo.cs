using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <summary>What the chosen items had before a bulk act (table <c>bulk_before</c>): <see cref="KeepAsync"/> before the write, <see cref="SealAsync"/> after it.</summary>
internal static class BulkBefore
{
    public static async ValueTask KeepAsync(SqlTx tx, Guid user, DateTimeOffset at, Guid[] ids, CancellationToken ct)
    {
        await tx.ExecAsync("delete from bulk_before where at < now() - interval '1 day'", ct);
        await tx.ExecAsync($"""
            insert into bulk_before (user_id, at, item_id, version, due_on, starts_on, not_before, due_time, area_id, assignee_id, rotation)
            select $1, $2, i.id, i.version, i.due_on, i.starts_on, i.not_before, i.due_time, i.area_id, i.assignee_id,
                   coalesce((select array_agg(r.user_id order by r.sort) from item_rotation r where r.item_id = i.id), array[]::uuid[])
            from item i where {Visible.Item} and i.id = any($3)
            on conflict do nothing
            """, ct, user, at, ids);
    }

    /// <summary>Forgets what the act did not change, and notes the version it made of the others.</summary>
    public static async ValueTask SealAsync(SqlTx tx, Guid user, DateTimeOffset at, CancellationToken ct)
    {
        await tx.ExecAsync("delete from bulk_before b using item i where i.id = b.item_id and b.user_id = $1 and b.at = $2 and i.version = b.version", ct, user, at);
        await tx.ExecAsync("update bulk_before b set version = i.version from item i where i.id = b.item_id and b.user_id = $1 and b.at = $2", ct, user, at);
    }
}

/// <param name="At">The moment of the bulk act.</param>
/// <param name="Done">The act was "Done": its completions go; else the items get back what they had.</param>
public sealed record BulkUndoInput(DateTimeOffset At, bool Done);

/// <summary>Takes back one bulk act of the person, the Undo of its notice. An item that changed since the act stays as it is.</summary>
[NoTool("the Undo of the page's notice; an AI takes its own calls back")]
public sealed class UndoBulk : Service<BulkUndoInput, int>
{
    public override ServiceInfo Info => new(Op.Write, "items.write") { GoesOut = false };

    protected override async ValueTask<Result<int>> Run(Call<BulkUndoInput> c)
    {
        var at = c.In.At;
        if (c.In.Done)
        {
            var ticks = await c.Tx.QueryAsync("select id from completion where done_by = $1 and done_at = $2 and source = 'tap'", r => r.GetGuid(0), c.Ct, c.UserId, at);
            var n = 0;
            foreach (var tick in ticks) if (await Items.TakeCompletionAsync(c.Tx, c.UserId, tick, c.Ct) is not null) n++;
            return n;
        }
        var ids = (await c.Tx.QueryAsync($"""
            select i.id from item i join bulk_before b on b.item_id = i.id
            where {Visible.Item} and b.user_id = $1 and b.at = $2 and i.version = b.version order by i.id for update of i
            """, r => r.GetGuid(0), c.Ct, c.UserId, at)).ToArray();
        await c.Tx.ExecAsync("""
            update item i set due_on = b.due_on, starts_on = b.starts_on, not_before = b.not_before, due_time = b.due_time,
                   area_id = (select a.id from area a where a.id = b.area_id), assignee_id = (select u.id from users u where u.id = b.assignee_id), version = i.version + 1, updated_at = now()
            from bulk_before b where b.item_id = i.id and b.user_id = $1 and b.at = $2 and i.id = any($3)
            """, c.Ct, c.UserId, at, ids);
        await c.Tx.ExecAsync("delete from item_rotation where item_id = any($1)", c.Ct, ids);
        await c.Tx.ExecAsync("""
            insert into item_rotation (item_id, user_id, sort)
            select b.item_id, x.id, (x.n - 1)::int from bulk_before b cross join lateral unnest(b.rotation) with ordinality x(id, n)
            join users u on u.id = x.id where b.user_id = $1 and b.at = $2 and b.item_id = any($3)
            """, c.Ct, c.UserId, at, ids);
        await c.Tx.ExecAsync("delete from bulk_before where user_id = $1 and at = $2", c.Ct, c.UserId, at);
        return ids.Length;
    }
}

/// <summary>Which of the chosen items the person may act on by marking: the household's and their own. A private item of another person, also one shared with them, is never changed that way.</summary>
[NoTool("the page's marking")]
public sealed class MarkableItems : Service<Guid[], Guid[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<Guid[]>> Run(Call<Guid[]> c) =>
        (await c.Sql.QueryAsync($"select i.id from item i where {Visible.Item} and i.parent_id is null and (i.owner_id is null or i.owner_id = $1) and i.id = any($2)", r => r.GetGuid(0), c.Ct, c.UserId, c.In)).ToArray();
}
