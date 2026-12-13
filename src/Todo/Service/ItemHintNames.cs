using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// The name in a toast that is about an item (base decision 571): "“Milch kaufen” deleted". Only the title of an item this caller may read, by the same visibility as every read of the app (<see cref="Visible.ItemInBin"/>: the household's items,
/// the caller's own private ones, the ones shared with them), and also when the item was just deleted (the bin keeps the row). Another person's private item, any other kind and an unknown id give null, and the toast shows its plain text.
/// </summary>
public sealed class ItemHintNames(RequestScope scope, ReadItemTitle read) : IHintNames
{
    public async ValueTask<string?> NameOf(string kind, Guid id, Caller caller, CancellationToken ct)
    {
        if (kind != "item") return null;
        var result = await scope.Run(read, id, ct);
        return result.Ok ? result.Value : null;
    }
}

/// <summary>The title of one item the person may read, also one that is in the bin; another person's private item is not found.</summary>
[NoTool("a toast asks for the name of its item; no AI reads titles through this")]
public sealed class ReadItemTitle : Service<Guid, string>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<string>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"select i.title from item i where {Visible.ItemInBin} and i.id = $2", r => r.GetString(0), c.Ct, c.UserId, c.In);
        return rows.Count == 0 ? Error.NotFound("item", "No such item.") : rows[0];
    }
}
