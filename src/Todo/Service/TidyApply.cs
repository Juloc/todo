using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Item">An overdue item, as "Aufräumen" lists it.</param>
/// <param name="What">"today", "monday" (the next Monday after today), "noday" (no day and no time; not for a repeating item), "day" (the day of <see cref="TidyEdit.Day"/>), "done" (ticked off today) or "keep" (the day stays; only with <paramref name="Edit"/>).</param>
/// <param name="Edit">What else changes with it, or null.</param>
public sealed record TidyChoice(Guid Item, string What, TidyEdit? Edit = null);

/// <param name="Title">The new title, or null.</param>
/// <param name="AreaSet">The area changes: to <paramref name="NewArea"/> when that is given, else to <paramref name="Area"/> (null: none).</param>
/// <param name="NewArea">The name of an area: the one of that name is taken, else it is made (needs areas.write).</param>
/// <param name="Repeat">"once", "1-day", "1-week", "2-week", "1-month" or "12-month" (<see cref="FactInput.Repeats"/>), or null.</param>
/// <param name="Day">The day the person chose, for the choice "day"; null otherwise.</param>
public sealed record TidyEdit(string? Title = null, bool AreaSet = false, Guid? Area = null, string? NewArea = null, string? Repeat = null, DateOnly? Day = null)
{
    internal bool Empty => Title is null && !AreaSet && Repeat is null && Day is null;
}

/// <param name="Run">Made by the caller (a UUID): one tidy of one person; every act of it carries the same.</param>
/// <param name="Act">The number of this act in the run, from 1, a new one for every act. The same run and act sent twice changes nothing twice.</param>
/// <param name="Items">What becomes of which item, at most <see cref="Tidy.Max"/>.</param>
public sealed record TidyInput(Guid Run, int Act, TidyChoice[] Items)
{
    public static readonly string[] Whats = ["today", "monday", "noday", "day", "done", "keep"];
}

/// <param name="Changed">How many items the act changed.</param>
/// <param name="LeftAlone">How many it did not touch: gone, not seen, no longer open or overdue, or a repeating one with "noday".</param>
/// <param name="Google">How many of the changed ones go to Google.</param>
public sealed record TidyApplied(int Act, int Changed, int LeftAlone, int Google);

/// <summary>
/// One act of "Aufräumen" on many overdue items, in one transaction and able to be taken back (<see cref="UndoTidy"/>). "today" and "monday" go through <see cref="ItemDay.MoveAsync"/>, "done" through <see cref="Items.TickAsync"/> (a completion, never a delete),
/// "noday" clears day and time, "keep" leaves the day. An <see cref="TidyEdit"/> goes first, through the logic of the item's own saves. An item that cannot take its choice is left alone and counted; it never stops the others. Runs whose last act was before yesterday (the person's day) are removed when a new one starts.
/// </summary>
[Tool]
public sealed class ApplyTidy(Zones zones, TimeProvider time, Permissions permissions) : ToolWrite<TidyInput, TidyApplied>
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
        if (v.Error is null && input.Items!.Any(x => x.What == "day" && x.Edit?.Day is null)) v.Fail("day", Validator.Required);
        foreach (var edit in (input.Items ?? []).Select(x => x?.Edit))
        {
            if (edit is null) continue;
            if (edit.Title is { } title) v.Text("title", title, 200);
            if (edit is { AreaSet: true, NewArea: { } name }) v.Text("name", name, 60);
            if (edit.Repeat is { } repeat && Array.IndexOf(FactInput.Repeats, repeat) < 0) v.Fail("repeat", Validator.NotValid);
        }
        return v.Error;
    }

    protected override async ValueTask<Result<TidyApplied>> Write(Call<TidyInput> c)
    {
        var now = time.GetUtcNow();
        var run = c.In.Run;
        // "keep" without anything else changes nothing and counts as nothing
        var asked = c.In.Items.DistinctBy(x => x.Item).Where(x => x.What != "keep" || x.Edit is { Empty: false }).ToArray();
        var choices = asked.ToDictionary(x => x.Item, x => x.What);
        var edits = asked.Where(x => x.Edit is { Empty: false }).ToDictionary(x => x.Item, x => x.Edit!);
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
        // a repeating one keeps a day (also one that only becomes repeating now)
        bool Repeats(ItemRow i) => edits.GetValueOrDefault(i.Id)?.Repeat is { } r ? r != "once" : i.Rule is not null;
        var take = rows.Where(i => TodayPlan.Due(i) is { } due && due < today && !(choices[i.Id] == "noday" && Repeats(i))).Select(i => i.Id).ToArray();
        var whats = take.Select(id => choices[id]).ToArray();
        var completions = whats.Select(w => w == "done" ? Ids.New() : (Guid?)null).ToArray();
        // what each item was, written before it changes; the version it is left at follows at the end
        await c.Tx.ExecAsync("""
            insert into tidy_step (run_id, act, item_id, what, due_on, starts_on, not_before, due_time, completion_id, after_version, before_version, was)
            select $1, $2, i.id, x.what, i.due_on, i.starts_on, i.not_before, i.due_time, x.completion, i.version, i.version,
                   case when i.id = any($6) then jsonb_build_object('title', i.title, 'area', i.area_id, 'kind', i.rule_kind, 'n', i.rule_n, 'unit', i.rule_unit, 'days', i.rule_days) end
            from unnest($3::uuid[], $4::text[], $5::uuid[]) x(id, what, completion) join item i on i.id = x.id
            """, c.Ct, run, c.In.Act, take, whats, completions, edits.Keys.ToArray());

        // household items first: a new area named for a household item and for a private one is then one household area
        var refused = new HashSet<Guid>();
        foreach (var row in rows.Where(i => take.Contains(i.Id) && edits.ContainsKey(i.Id)).OrderByDescending(i => i.Household))
            if (!await EditAsync(c, row.Id, edits[row.Id])) refused.Add(row.Id);
        if (refused.Count > 0)
        {
            await c.Tx.ExecAsync("delete from tidy_step where run_id = $1 and act = $2 and item_id = any($3)", c.Ct, run, c.In.Act, refused.ToArray());
            take = [.. take.Where(id => !refused.Contains(id))];
            completions = [.. take.Select(id => choices[id] == "done" ? Ids.New() : (Guid?)null)];
            await c.Tx.ExecAsync("update tidy_step t set completion_id = x.completion from unnest($3::uuid[], $4::uuid[]) x(id, completion) where t.run_id = $1 and t.act = $2 and t.item_id = x.id", c.Ct, run, c.In.Act, take, completions);
        }

        Guid[] Of(string what) => take.Where(id => choices[id] == what).ToArray();
        if (Of("today") is { Length: > 0 } toToday) await ItemDay.MoveAsync(c.Tx, c.UserId, toToday, today, c.Ct);
        if (Of("monday") is { Length: > 0 } toMonday) await ItemDay.MoveAsync(c.Tx, c.UserId, toMonday, monday, c.Ct);
        foreach (var on in Of("day").GroupBy(id => edits[id].Day!.Value)) await ItemDay.MoveAsync(c.Tx, c.UserId, [.. on], on.Key, c.Ct);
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
        await c.Tx.ExecAsync("update tidy_step t set after_version = i.version from item i where i.id = t.item_id and t.run_id = $1 and t.act = $2", c.Ct, run, c.In.Act);
        var google = await Tidy.GoogleCountAsync(c.Tx, c.UserId, [.. changed], c.Ct);
        if (google > 0) await Tidy.SyncSoonAsync(c.Tx, c.UserId, now, c.Ct);
        return new TidyApplied(c.In.Act, changed.Count, ids.Length - changed.Count, google);
    }

    /// <summary>
    /// Title, area and repeat of one item, through the logic of its own saves. False: it cannot take one of them and nothing of it was written (somebody else's private item keeps its area, a household item stays out of a private
    /// area, a new area needs areas.write, a rotation is not thrown away).
    /// </summary>
    private async ValueTask<bool> EditAsync(Call<TidyInput> c, Guid id, TidyEdit edit)
    {
        if (await Family.LockAsync(c.Tx, c.UserId, id, c.Ct) is not { } found || await ItemSnap.ReadAsync(c.Tx, c.UserId, id, c.Ct) is not { } was) return false;
        if (edit.Repeat == "once" && was.Rotation.Length > 0) return false;
        if (edit.AreaSet)
        {
            if (found.Owner is { } o && o != c.UserId) return false;
            var area = edit.Area;
            if (edit.NewArea?.Trim() is { } name)
            {
                var same = await c.Tx.QueryAsync($"select a.id from area a where {Visible.Area} and lower(a.name) = lower($2) and (not $3 or a.owner_id is null) order by (a.owner_id is null) limit 1",
                    r => r.GetGuid(0), c.Ct, c.UserId, name, was.Household);
                if (same.Count > 0) area = same[0];
                else if (!permissions.Has(c.Caller!.Role, "areas.write")) return false;
                else area = await SaveArea.InsertAsync(c.Tx, was.Household ? null : c.UserId, name, "list", null, c.Ct);
            }
            if (area != was.AreaId)
            {
                var moved = await SetAreaOfItems.SetAsync(c.Tx, c.UserId, [id], area, c.Ct);
                if (!moved.Ok || moved.Value.Changed == 0) return false;
                was = (await ItemSnap.ReadAsync(c.Tx, c.UserId, id, c.Ct))!;
            }
        }
        if (edit.Title is null && edit.Repeat is null) return true;
        var input = new ItemInput(id, was.Version, edit.Title ?? was.Title, was.Note, was.Household, was.AreaId, was.Comes, was.N, was.Unit, was.Days, was.StartsOn, was.DueOn, was.Minutes, KeepWhose: true,
            Holds: was.Holds, Priority: was.Priority, MinPart: was.MinPart, Splittable: was.Splittable, NotBefore: was.NotBefore, NoReminder: was.NoReminder, DueTime: was.DueTime);
        if (edit.Repeat is { } repeat) input = await ChangeFact.RepeatAsync(c, was, input, repeat, zones, time);
        if (input.Comes == "once" && input.DueOn is { } due && input.NotBefore > due) input = input with { NotBefore = due };
        // the title was checked with the input; an imported one the form would refuse does not block the repeat
        return (await Items.SaveAsync(c, input, zones, time)).Ok;
    }
}
