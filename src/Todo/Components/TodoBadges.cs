using System.Collections.Concurrent;
using Base.Service;
using Base.Ui;

namespace Todo.Components;

/// <summary>
/// The menu's counts on EVERY page, from memory (<see cref="IMenuBadges"/>): Eingang and Heute only (Demnächst has none). Today, Eingang and Demnächst note what they read in <see cref="Set"/> (a count per person, no
/// database here); a page that reads neither shows the last count, so the badges are the same on every page. A person who has not opened one of those pages since the app started sees none until then.
/// </summary>
public sealed class TodoBadges : IMenuBadges
{
    private readonly ConcurrentDictionary<Guid, (int Inbox, int Open)> _counts = new();

    public void Set(Guid user, int inbox, int open) => _counts[user] = (inbox, open);

    /// <summary>Eingang's own page knows only its count; Heute keeps the last one.</summary>
    public void SetInbox(Guid user, int inbox) => _counts.AddOrUpdate(user, (inbox, 0), (_, old) => (inbox, old.Open));

    public MenuBadge For(Place place, Caller caller)
    {
        if (!_counts.TryGetValue(caller.UserId, out var n)) return MenuBadge.None;
        return place.Path switch { "/inbox" => MenuBadge.Of(n.Inbox), "/" => MenuBadge.Of(n.Open), _ => MenuBadge.None };
    }
}
