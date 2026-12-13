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

    /// <summary>
    /// The people of the coming occurrences on <paramref name="days"/> (in order), as a forecast: the first is exactly <see cref="Next"/>; after each occurrence is given to a person that person counts
    /// one more before the next day is asked, so the chore goes round (the people away on a day are skipped as in <see cref="Next"/>). Null entries for an empty rotation.
    /// </summary>
    public static Seat?[] Sequence(IReadOnlyList<Seat> seats, IReadOnlyList<AwaySpan> away, IReadOnlyList<DateOnly> days)
    {
        var counted = new List<Seat>(seats);
        var turns = new Seat?[days.Count];
        for (var k = 0; k < days.Count; k++)
        {
            var next = Next(counted, away, days[k]);
            turns[k] = next;
            if (next is null) continue;
            var at = counted.FindIndex(x => x.User == next.User);
            counted[at] = next with { Times = next.Times + 1 };
        }
        return turns;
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

    /// <summary>The people of the item's coming occurrences on <paramref name="days"/> in turn (<see cref="Rotation.Sequence"/>); null when the item does not rotate.</summary>
    public Seat?[]? Sequence(Guid item, IReadOnlyList<DateOnly> days) => seats.TryGetValue(item, out var list) ? Rotation.Sequence(list, away, days) : null;
}
