using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <summary>A title and note an item held before a newer one from Google replaced them.</summary>
public sealed record KeptText(string Title, string Note);

[NoTool("part of the history window")]
public sealed class ReadKeptTexts : Service<Guid, KeptText[]>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<KeptText[]>> Run(Call<Guid> c) =>
        (await c.Sql.QueryAsync($"select k.title, k.note from item_kept_text k join item i on i.id = k.item_id where {Visible.Item} and k.item_id = $2 order by k.id desc limit 20",
            r => new KeptText(r.GetString(0), r.GetString(1)), c.Ct, c.UserId, c.In)).ToArray();
}
