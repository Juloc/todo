using Base.Core;
using Base.Data;
using Base.Service;

namespace Todo.Services;

/// <summary>What the person's yes to a tool covers at Google: nothing (every ordinary tool), adding and changing in a list that is not opened for the AI, or deleting tasks there too. Only a tool that says <see cref="ServiceInfo.GoesOut"/> (the person approves exactly its values each time) may cover more than nothing.</summary>
public enum GoogleYes { None, Change, Delete }

/// <summary>
/// The base of every writing tool of this app, and the ONE place that decides what the AI may do to a linked Google list (docs/GOOGLE-SYNC.md, section 10): a service writes in <see cref="Write"/>, and when the call did not come from a page,
/// what it touched is looked at before the transaction commits. An item of a linked list whose switch "the AI may write here" is off, or a change that would delete a task at Google (whatever the switch says), refuses the WHOLE call: an error rolls it back,
/// so nothing changed, and it names the tool that asks the person. What was touched is noted by the triggers of migration 019, so no tool can forget to say it. A call from a page only pays the one comparison.
/// </summary>
public abstract class ToolWrite<TIn, TOut> : Service<TIn, TOut>
{
    /// <summary>The write itself, what <see cref="Service{TIn, TOut}.Run"/> is for any other service.</summary>
    protected abstract ValueTask<Result<TOut>> Write(Call<TIn> c);

    /// <summary>What the person's yes to this tool covers.</summary>
    public virtual GoogleYes Yes => GoogleYes.None;

    protected sealed override async ValueTask<Result<TOut>> Run(Call<TIn> c)
    {
        if (c.Caller.Via == Via.Browser) return await Write(c);
        await c.Tx.ExecAsync("select set_config('todo.tool', 'on', true), set_config('todo.touched', '', true)", c.Ct);
        var done = await Write(c);
        if (!done.Ok || Yes == GoogleYes.Delete) return done;
        return await GoogleTouch.RefusalAsync(c.Tx, Yes, c.Ct) is { } refused ? refused : done;
    }
}

/// <summary>Reads what the triggers noted in this transaction and says why the call is refused.</summary>
internal static class GoogleTouch
{
    public const string Closed = "google.ai_closed", Deletes = "google.ai_delete";

    public static async ValueTask<Error?> RefusalAsync(SqlTx tx, GoogleYes yes, CancellationToken ct)
    {
        var noted = (await tx.QueryAsync("select coalesce(current_setting('todo.touched', true), '')", r => r.GetString(0), ct))[0];
        if (noted.Length == 0) return null;
        HashSet<string> changed = [], deleted = [];
        foreach (var one in noted.Split(' ', StringSplitOptions.RemoveEmptyEntries)) (one[0] == 'b' ? deleted : changed).Add(one[1..]);
        changed.ExceptWith(deleted);          // an item that leaves is counted once, as leaving
        if (yes == GoogleYes.Change) changed.Clear();
        var closed = $"{Items(changed.Count)} in a Google list that the person has not opened for the AI. Add or change one with write_google_item (the person approves it each time), or the person switches the list on in Settings, Google Tasks.";
        if (deleted.Count > 0)
            return Error.Forbidden(Deletes, $"Nothing was changed. {Items(deleted.Count)} in a Google list and would be deleted at Google. Only take_out_of_google does that (the person approves it each time)." + (changed.Count > 0 ? " " + closed : ""));
        return changed.Count > 0 ? Error.Forbidden(Closed, "Nothing was changed. " + closed) : null;
    }

    private static string Items(int n) => n == 1 ? "1 item is" : $"{n} items are";
}
