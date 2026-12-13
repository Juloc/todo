using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// The bin of the items (decision 484): deleting sets <c>item.deleted_at</c>, the item stays <see cref="Bin.Keep"/> (30 days) and the base's purge removes it then (<c>AddBinPurge("item")</c>).
/// // stopgap for base: Bin for shared rows. The base's <see cref="Bin.DeleteAsync"/> and <see cref="Bin.RestoreAsync"/> check <c>user_id</c>, but an item belongs to the household (<c>owner_id</c> may be null) and is seen through
/// <see cref="Visible.Item"/>; so the two updates are written here with the same visibility and the same rule of who may delete (the household's item any adult, a private one only its owner).
/// </summary>
internal static class ItemBin
{
    /// <summary>A moment to the millisecond, so it can travel in an address (the undo of a bulk delete names it) and be found again.</summary>
    public static DateTimeOffset Moment(TimeProvider time)
    {
        var now = time.GetUtcNow();
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    /// <summary>Moves the live, top-level items of the person's sight (that they may delete) to the bin; the children go with their parent (they are not seen without it). Returns how many.</summary>
    public static async ValueTask<int> DeleteAsync(SqlTx tx, Guid person, Guid[] ids, int? version, DateTimeOffset at, CancellationToken ct) =>
        await tx.ExecAsync($"update item i set deleted_at = $3 where {Visible.Item} and i.parent_id is null and i.id = any($2) and ($4::int is null or i.version = $4) and (i.owner_id is null or i.owner_id = $1)", ct, person, ids, at, version);

    /// <summary>
    /// Takes items out of the bin: the ones named, or all that went in at <paramref name="at"/> (a bulk delete's undo); only within <see cref="Bin.Keep"/>, only ones the person could see and may delete. Returns how many.
    /// </summary>
    public static async ValueTask<int> RestoreAsync(SqlTx tx, Guid person, Guid[]? ids, DateTimeOffset? at, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync($"update item i set deleted_at = null where i.deleted_at is not null and i.deleted_at > $4 and {Visible.ItemInBin} and i.parent_id is null and (i.owner_id is null or i.owner_id = $1) and (($2::uuid[] is not null and i.id = any($2)) or ($3::timestamptz is not null and i.deleted_at = $3))",
            ct, person, ids, at, now - Bin.Keep);
}

/// <summary>Takes items out of the bin (the undo of a delete): by id, or all that a bulk delete put in at one moment. Only the person's own sight and right, only within 30 days.</summary>
[NoTool("an agent never restores; the person undoes a delete on the page")]
public sealed class RestoreItems(TimeProvider time) : Service<RestoreInput, int>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(RestoreInput input)
    {
        var v = new Validator();
        if (input.Ids is null && input.At is null) v.Fail("ids", Validator.Required);
        else if (input.Ids is { Length: > BulkInput.Max }) v.Fail("ids", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<int>> Run(Call<RestoreInput> c)
    {
        var n = await ItemBin.RestoreAsync(c.Tx, c.UserId, c.In.Ids, c.In.At, time.GetUtcNow(), c.Ct);
        return n == 0 ? Error.NotFound() : n;
    }
}

/// <param name="Ids">The items to take back, or null.</param>
/// <param name="At">All the items that went into the bin at this moment (a bulk delete), or null.</param>
public sealed record RestoreInput(Guid[]? Ids, DateTimeOffset? At);
