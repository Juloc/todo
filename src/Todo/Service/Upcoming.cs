using Base.Core;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <param name="Start">The first day of the window (<c>?day=</c>), or null for today.</param>
public sealed record UpcomingQuery(DateOnly? Start);

/// <summary>
/// Upcoming (docs/ARCHITECTURE.md, section 7): the same batch as Today (<see cref="ReadToday.LoadAsync"/>, one trip), planned by <see cref="UpcomingPlan"/> for the 14 days from the start. "Today" is the caller's day in base's zone.
/// </summary>
[NoTool("the page of the next days is a page's part")]
public sealed class ReadUpcoming(Zones zones, TimeProvider time) : Service<UpcomingQuery, UpcomingView>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<UpcomingView>> Run(Call<UpcomingQuery> c)
    {
        var today = Days.Today(zones, c.Caller, time);
        var start = UpcomingPlan.Start(today, c.In.Start);
        var d = await ReadToday.LoadAsync(c.Sql, c.UserId, today, start.AddDays(UpcomingPlan.Span - 1), c.Ct);
        return UpcomingPlan.Plan(d.Items, today, start, d.Capped, c.UserId, d.Book, d.Inbox);
    }
}
