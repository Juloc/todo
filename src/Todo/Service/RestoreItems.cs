using Base.Core;
using Base.Data;
using Base.Service;

namespace Todo.Services;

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
        var n = await Items.UnbinAsync(c.Tx, c.UserId, c.In.Ids, c.In.At, time.GetUtcNow(), c.Ct);
        return n == 0 ? Error.NotFound() : n;
    }
}

/// <param name="Ids">The items to take back, or null.</param>
/// <param name="At">All the items that went into the bin at this moment (a bulk delete), or null.</param>
public sealed record RestoreInput(Guid[]? Ids, DateTimeOffset? At);
