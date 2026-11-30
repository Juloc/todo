using Base.Core;
using Base.Data;
using Npgsql;

namespace Todo.Areas;

public sealed record Area(Guid Id, string Name, string Icon, int Cat, int Chores);

/// <summary>The areas of a person (kitchen, bathroom, garden). Every statement names the owner (DATA-03).</summary>
public sealed class AreaStore(NpgsqlDataSource db)
{
    private static Area Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt16(3), r.GetInt32(4));

    public Task<List<Area>> AllAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync(
            """
            select a.id, a.name, a.icon, a.cat, (select count(*)::int from chore c where c.area_id = a.id and c.user_id = a.user_id)
            from area a where a.user_id = $1 order by lower(a.name), a.id
            """, Read, ct, userId);

    public Task<bool> NameTakenAsync(Guid userId, string name, Guid? except, CancellationToken ct = default) =>
        db.ScalarAsync<bool>("select exists (select 1 from area where user_id = $1 and lower(name) = lower($2) and ($3::uuid is null or id <> $3))", ct, userId, name, except);

    public async Task<Area> CreateAsync(Guid userId, string name, string icon, int cat, CancellationToken ct = default) =>
        (await db.FirstAsync("insert into area (id, user_id, name, icon, cat) values ($1, $2, $3, $4, $5) returning id, name, icon, cat, 0",
            Read, ct, Ids.New(), userId, name, icon, (short)cat))!;

    public Task<Area?> UpdateAsync(Guid userId, Guid id, string name, string icon, int cat, CancellationToken ct = default) =>
        db.FirstAsync(
            """
            update area set name = $3, icon = $4, cat = $5 where user_id = $1 and id = $2
            returning id, name, icon, cat, (select count(*)::int from chore c where c.area_id = area.id and c.user_id = area.user_id)
            """, Read, ct, userId, id, name, icon, (short)cat);

    /// <summary>Deletes an area; its chores stay, without an area.</summary>
    public async Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.ExecAsync("delete from area where user_id = $1 and id = $2", ct, userId, id) == 1;
}
