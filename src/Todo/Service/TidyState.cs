using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Run">The newest run whose last act was today (the person's day) with something not taken back, or null (then every number is 0).</param>
/// <param name="Changed">How many items it still holds changed.</param>
/// <param name="Google">How many of those go to Google.</param>
/// <param name="Waiting">How many of those still wait to be sent.</param>
/// <param name="Refused">How many of those Google refused for good.</param>
public sealed record TidyState(Guid? Run, int Changed, int Google, int Waiting, int Refused)
{
    /// <summary>What needs the person beside it: the questions about repeats of Google's own (<see cref="Todo.Google.AnswerSeries"/>).</summary>
    public Todo.Google.SeriesAsk[] Series { get; init; } = [];
}

/// <summary>Where the person's last tidy stands, also how far Google is with it.</summary>
[NoTool("the window of the page asks for its own last run")]
public sealed class ReadTidyState(Zones zones, TimeProvider time) : Service<None, TidyState>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<TidyState>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync($"""
            with run as (
              select r.id from tidy_run r where r.user_id = $1 and r.last_at >= $2 and exists (select 1 from tidy_step t where t.run_id = r.id and t.undone_at is null)
              order by r.last_at desc limit 1),
            held as (select distinct t.run_id, t.item_id from tidy_step t join run on run.id = t.run_id where t.undone_at is null),
            sent as (
              select h.run_id, {Tidy.GoesToGoogle("h.item_id")} as google,
                     exists (select 1 from google_outbox o where o.item_id = h.item_id and o.user_id = $1 and o.op = 'upsert' and not o.failed) as waiting,
                     exists (select 1 from google_outbox o where o.item_id = h.item_id and o.user_id = $1 and o.op = 'upsert' and o.failed) as refused
              from held h)
            select run_id, count(*)::int, (count(*) filter (where google))::int, (count(*) filter (where google and waiting))::int, (count(*) filter (where google and refused))::int
            from sent group by run_id
            """, r => new TidyState(r.GetGuid(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4)), c.Ct, c.UserId, Days.StartOf(Days.Today(zones, c.Caller, time), zones.For(c.Caller)));
        var asks = await c.Sql.QueryAsync("""
            select list_id, title_key, title, n, unit, next_due, answer, coalesce(items, '{}') from google_series
            where user_id = $1 and (answer is null or (answered_at > now() - interval '1 day' and (undo is not null or answer = 'no'))) order by answered_at nulls first, title limit 20
            """, r => new Todo.Google.SeriesAsk(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt16(3), r.GetString(4), r.GetFieldValue<DateOnly>(5), r.TextOrNull(6), r.GetFieldValue<Guid[]>(7)), c.Ct, c.UserId);
        return (rows.Count > 0 ? rows[0] : new TidyState(null, 0, 0, 0, 0)) with { Series = [.. asks] };
    }
}
