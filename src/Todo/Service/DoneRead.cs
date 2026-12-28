using Base.Core;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Words">Words in the title or the note.</param>
/// <param name="Areas">Only what was done in one of these areas (a step counts with its project's area).</param>
/// <param name="People">Only what one of these people did.</param>
/// <param name="After">The rows after this one; null: the newest.</param>
public sealed record DoneQuery(string? Words = null, Guid[]? Areas = null, Guid[]? People = null, DoneCursor? After = null);

/// <summary>Everything done that the person may see, newest day first, <see cref="Size"/> at a time (the page "Erledigt"). The filters are asked of the database, so each page is full. One batch.</summary>
[NoTool("the list of the page; a tool reads an item's history with read_item")]
public sealed class ReadDone(Zones zones, TimeProvider time) : Service<DoneQuery, DoneView>
{
    public const int Size = 50;

    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<DoneView>> Run(Call<DoneQuery> c)
    {
        var words = string.IsNullOrWhiteSpace(c.In.Words) ? null : c.In.Words.Trim();
        var like = words is null ? null : "%" + words.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var batch = c.Sql.Batch();
        var rows = batch.Add($"""
            select {ItemSql.CompletionColumns}, coalesce(i.area_id, p.area_id)
            from completion k join item i on i.id = k.item_id left join item p on p.id = i.parent_id left join users u on u.id = k.done_by
            where {Visible.Item} and ($2::text is null or i.title ilike $2 or i.note ilike $2)
              and ($3::uuid[] is null or coalesce(i.area_id, p.area_id) = any($3)) and ($4::uuid[] is null or k.done_by = any($4))
              and ($5::date is null or (k.done_on, k.done_at, k.id) < ($5::date, $6::timestamptz, $7::uuid))
            order by k.done_on desc, k.done_at desc, k.id desc limit {Size + 1}
            """, r => new DoneRow(ItemSql.ReadCompletion(r), r.IsDBNull(9) ? null : r.GetGuid(9)),
            c.UserId, like, c.In.Areas is { Length: > 0 } a ? a : null, c.In.People is { Length: > 0 } w ? w : null, c.In.After?.Day, c.In.After?.At, c.In.After?.Id);
        var areas = batch.Add($"select a.id, a.name, a.icon, a.owner_id is null, a.color::int, a.resting from area a where {Visible.Area} order by a.sort, lower(a.name), a.id",
            r => new BoardArea(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.GetBoolean(5)), c.UserId);
        var people = batch.Add($"select u.id, u.name from users u where {Family.Person} order by lower(u.name), u.id", r => new PersonRow(r.GetGuid(0), r.GetString(1)));
        await batch.RunAsync(c.Ct);
        DoneRow[] shown = [.. rows.Items.Take(Size)];
        DoneCursor? next = rows.Items.Count > Size && shown[^1].Completion is var last ? new(last.DoneOn, last.DoneAt, last.Id) : null;
        return new DoneView(Days.Today(zones, c.Caller, time), shown, next, [.. areas.Items], [.. people.Items]);
    }
}
