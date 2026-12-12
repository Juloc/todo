using System.Collections.Concurrent;
using Base.Service;
using Base.Ui;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The menu's counts on EVERY page, from memory (<see cref="IMenuBadges"/>): Eingang and Heute only (Demnächst has none). Today, Eingang and Demnächst note what they read in <see cref="Set"/> (a count per person, no
/// database here); a page that reads neither shows the last count, so the badges are the same on every page. A person who has not opened one of those pages since the app started sees none until then.
/// A write (any post) raises the epoch (<see cref="Touch"/>); a page that does not read the counts itself asks <see cref="Ensure"/>, which reads them again when they are older than the last write (F10).
/// </summary>
public sealed class TodoBadges : IMenuBadges
{
    private readonly ConcurrentDictionary<Guid, (int Inbox, int Open, long Epoch)> _counts = new();
    private long _epoch;

    public void Set(Guid user, int inbox, int open) => _counts[user] = (inbox, open, Volatile.Read(ref _epoch));

    /// <summary>Eingang's own page knows only its count; Heute keeps the last one (and the age of it).</summary>
    public void SetInbox(Guid user, int inbox) => _counts.AddOrUpdate(user, (inbox, 0, -1), (_, old) => (inbox, old.Open, old.Epoch));

    /// <summary>A write happened: every person's counts are older than it.</summary>
    public void Touch() => Interlocked.Increment(ref _epoch);

    /// <summary>True when the person's counts are unknown or older than the last write.</summary>
    public bool IsStale(Guid user) => !_counts.TryGetValue(user, out var n) || n.Epoch < Volatile.Read(ref _epoch);

    /// <summary>Reads Heute's numbers again when the counts are stale, so the menu of a page that is not Heute, Eingang or Demnächst follows a delete, a move or a change in place.</summary>
    public async ValueTask Ensure(PageContext c, ReadToday read)
    {
        var user = c.Caller?.UserId ?? Guid.Empty;
        if (!IsStale(user)) return;
        if ((await c.Run(read, new TodayQuery(null))) is { Ok: true } r) Set(user, r.Value.Inbox, r.Value.Open);
    }

    public MenuBadge For(Place place, Caller caller)
    {
        if (!_counts.TryGetValue(caller.UserId, out var n)) return MenuBadge.None;
        return place.Path switch { "/inbox" => MenuBadge.Of(n.Inbox), "/" => MenuBadge.Of(n.Open), _ => MenuBadge.None };
    }
}
