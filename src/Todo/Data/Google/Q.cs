using Base.Data;
using Npgsql;

namespace Todo.Google;

/// <summary>Plain SQL on one connection and transaction (the sync's own units of work). Values always travel as parameters (DATA-01).</summary>
internal sealed class Q(NpgsqlConnection conn, NpgsqlTransaction tx)
{
    public Task<int> ExecAsync(string sql, CancellationToken ct, params object?[] args) => conn.ExecAsync(tx, sql, ct, args);

    public async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }

    public async Task<T?> FirstAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args) where T : class =>
        (await QueryAsync(sql, map, ct, args)).FirstOrDefault();

    /// <summary>Everything the sync writes into Todo runs with <c>todo.sync = on</c> (for this transaction only), so the trigger that queues pushes skips it: no echo.</summary>
    public Task BeginSyncAsync(CancellationToken ct) => ExecAsync("select set_config('todo.sync', 'on', true)", ct);

    public static async Task<T> InSyncAsync<T>(NpgsqlDataSource db, Func<Q, Task<T>> work, CancellationToken ct) =>
        await db.InTransactionAsync(async (c, t) =>
        {
            var q = new Q(c, t);
            await q.BeginSyncAsync(ct);
            return await work(q);
        }, ct);

    public static async Task<T> InTxAsync<T>(NpgsqlDataSource db, Func<Q, Task<T>> work, CancellationToken ct) =>
        await db.InTransactionAsync((c, t) => work(new Q(c, t)), ct);
}
