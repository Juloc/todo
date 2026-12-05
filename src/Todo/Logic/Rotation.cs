using Todo.Data;

namespace Todo.Logic;

/// <summary>
/// Who is next in a rotating chore (docs/ARCHITECTURE.md, section 3), pure: among the people of the rotation who are not away on the due day, the one who did the chore the fewest times
/// (the whole history of that item; whoever ticked it counts for who did it); a tie goes to the one first in the fixed order (<see cref="Seat.Sort"/>). When everybody is away the first in
/// the order is next, so the chore never has nobody. Without people there is no next.
/// </summary>
public static class Rotation
{
    /// <summary>Is the person away on <paramref name="day"/> (both ends of a span count)?</summary>
    public static bool IsAway(IReadOnlyList<AwaySpan> away, Guid user, DateOnly day)
    {
        for (var k = 0; k < away.Count; k++)
            if (away[k].User == user && away[k].From <= day && day <= away[k].To) return true;
        return false;
    }

    /// <summary>The next person for the due day <paramref name="day"/>, or null for an empty rotation.</summary>
    public static Seat? Next(IReadOnlyList<Seat> seats, IReadOnlyList<AwaySpan> away, DateOnly day)
    {
        if (seats.Count == 0) return null;
        Seat? first = null, best = null;
        foreach (var s in seats)
        {
            if (first is null || s.Sort < first.Sort) first = s;
            if (IsAway(away, s.User, day)) continue;
            if (best is null || s.Times < best.Times || (s.Times == best.Times && s.Sort < best.Sort)) best = s;
        }
        return best ?? first;
    }
}

/// <summary>
/// What Today needs to name the person of each rotating chore: the people of every rotation with their counts, and the spans that people are away. Built by <c>ReadToday</c> from two
/// statements; <see cref="Empty"/> when nothing rotates.
/// </summary>
public sealed class RotationBook(IReadOnlyDictionary<Guid, List<Seat>> seats, IReadOnlyList<AwaySpan> away)
{
    public static readonly RotationBook Empty = new(new Dictionary<Guid, List<Seat>>(), []);

    /// <summary>The next person of the item's rotation on the day, or null when the item does not rotate.</summary>
    public Seat? Next(Guid item, DateOnly day) => seats.TryGetValue(item, out var list) ? Rotation.Next(list, away, day) : null;
}
