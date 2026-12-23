using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <summary>An item in the bin: <see cref="GoneOn"/> is the day it goes for good (the person's day, thirty days after it went in).</summary>
public sealed record BinRow(Guid Id, string Title, DateTimeOffset DeletedAt, DateOnly GoneOn);

/// <summary>
/// The items the person may bring back: top-level items in the bin for less than <see cref="Bin.Keep"/>, whose owner key is the person's own or the household's (the same rule as <see cref="Items.UnbinAsync"/>) and that the person could see
/// (<see cref="Visible.ItemInBin"/>). Newest first, at most <see cref="Cap"/>. Another person's private item is never in it.
/// </summary>
[Tool]
public sealed class ListBin(Zones zones, TimeProvider time) : Service<None, BinRow[]>
{
    public const int Cap = 100;

    public override ServiceInfo Info => new(Op.Read, "items.read") { ForeignText = true };

    protected override async ValueTask<Result<BinRow[]>> Run(Call<None> c)
    {
        var zone = zones.For(c.Caller);
        var rows = await c.Sql.QueryAsync($"""
            select i.id, i.title, i.deleted_at from item i
            where i.deleted_at is not null and i.parent_id is null and i.deleted_at > $2 and {Visible.ItemInBin} and i.owner_key = any($3)
            order by i.deleted_at desc, i.id limit {Cap}
            """, r => (Id: r.GetGuid(0), Title: r.GetString(1), At: r.GetFieldValue<DateTimeOffset>(2)), c.Ct, c.UserId, time.GetUtcNow() - Bin.Keep, BinKeys.For(c.UserId));
        return rows.ConvertAll(r => new BinRow(r.Id, r.Title, r.At, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(r.At + Bin.Keep, zone).DateTime))).ToArray();
    }
}
