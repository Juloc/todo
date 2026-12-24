using Todo.Data;

namespace Todo.Logic;

/// <summary>What the columns of a list are made by (<c>?by=</c>).</summary>
public enum GroupBy { Day, Area, Person }

/// <summary>What a column says: its kind decides its title, what a row under it need not repeat, and what its "+" sets.</summary>
public enum GroupKind { Late, Today, Tomorrow, Day, Week, NextWeek, Later, NoDay, Area, NoArea, Person, Household, Done }

/// <summary>One column: <see cref="Day"/> for a day column, <see cref="Id"/> for an area or a person, <see cref="Name"/> their name. <see cref="AddDay"/> is the day a new item of this column gets.</summary>
public sealed record BoardGroup(string Key, GroupKind Kind, BoardRow[] Rows, DateOnly? Day = null, Guid? Id = null, string? Name = null, string? Icon = null, DateOnly? AddDay = null);

/// <summary>
/// The columns of a list (docs/ARCHITECTURE.md, section 7), pure: by day (late, today, tomorrow, then "this week" up to Sunday, "next week", "later", "no day"; Demnächst has each of its first seven days as a column),
/// by area (the areas' own order, without one last) or by person (the reader first, the others by name, the household last). What was done comes last, always, as <see cref="GroupKind.Done"/>.
/// </summary>
public static class BoardGroups
{
    /// <summary>In Demnächst the days after today that each have a column.</summary>
    public const int NextDays = 7;

    public static BoardGroup[] Of(IReadOnlyList<BoardRow> rows, GroupBy by, string view, DateOnly today, DateOnly day, bool search, IReadOnlyList<BoardArea> areas, IReadOnlyList<PersonRow> people, Guid me)
    {
        var open = rows.Where(r => r.Done is null).ToArray();
        var done = rows.Where(r => r.Done is not null).ToArray();
        var groups = by switch
        {
            GroupBy.Area => ByArea(open, areas),
            GroupBy.Person => ByPerson(open, people, me),
            _ => ByDay(open, view, today, day, search),
        };
        if (done.Length > 0) groups.Add(new BoardGroup("done", GroupKind.Done, done));
        return [.. groups];
    }

    /// <summary>The day's own Sunday: the last day of a week.</summary>
    public static DateOnly Sunday(DateOnly day) => day.AddDays((7 - (int)day.DayOfWeek) % 7);

    private static List<BoardGroup> ByDay(BoardRow[] open, string view, DateOnly today, DateOnly day, bool search)
    {
        var sunday = Sunday(today);
        var found = new Dictionary<string, (int Order, BoardGroup Head, List<BoardRow> Rows)>(StringComparer.Ordinal);
        void Put(int order, BoardGroup head, BoardRow? row)
        {
            if (!found.TryGetValue(head.Key, out var g)) found[head.Key] = g = (order, head, []);
            if (row is not null) g.Rows.Add(row);
        }
        BoardGroup Single(DateOnly d) => new(Days.Text(d), d == today ? GroupKind.Today : d == today.AddDays(1) ? GroupKind.Tomorrow : GroupKind.Day, [], Day: d, AddDay: d);
        var shownDay = view == "today" && !search && day != today;
        foreach (var r in open)
        {
            if (r.Due is not { } due) Put(2000, new BoardGroup("none", GroupKind.NoDay, []), r);
            else if (shownDay) Put(0, Single(day), r);
            else if (due < today) Put(-1, new BoardGroup("late", GroupKind.Late, []), r);
            else if (due <= today.AddDays(1) || (view == "next" && !search && due <= today.AddDays(NextDays))) Put(due.DayNumber - today.DayNumber, Single(due), r);
            else if (due <= sunday) Put(500, new BoardGroup("week", GroupKind.Week, [], AddDay: sunday), r);
            else if (due <= sunday.AddDays(7)) Put(600, new BoardGroup("nextweek", GroupKind.NextWeek, [], AddDay: sunday.AddDays(1)), r);
            else Put(700, new BoardGroup("later", GroupKind.Later, [], AddDay: today.AddDays(30)), r);
        }
        // today and tomorrow stand on Heute also when empty, so one can add to them
        if (view == "today" && !search && day == today)
            for (var n = 0; n < 2; n++) Put(n, Single(today.AddDays(n)), null);
        return [.. found.Values.OrderBy(g => g.Order).Select(g => g.Head with { Rows = Sorted(g.Rows) })];
    }

    private static List<BoardGroup> ByArea(BoardRow[] open, IReadOnlyList<BoardArea> areas)
    {
        var list = new List<BoardGroup>();
        foreach (var a in areas)
        {
            var rows = open.Where(r => r.AreaId == a.Id).ToList();
            if (rows.Count > 0) list.Add(new BoardGroup("a-" + a.Id.ToString("N"), GroupKind.Area, Sorted(rows), Id: a.Id, Name: a.Name, Icon: a.Icon));
        }
        var none = open.Where(r => r.AreaId is not { } id || !areas.Any(a => a.Id == id)).ToList();
        if (none.Count > 0) list.Add(new BoardGroup("noarea", GroupKind.NoArea, Sorted(none)));
        return list;
    }

    private static List<BoardGroup> ByPerson(BoardRow[] open, IReadOnlyList<PersonRow> people, Guid me)
    {
        var list = new List<BoardGroup>();
        foreach (var p in people.OrderByDescending(p => p.Id == me))      // a stable order: the reader, then the others as given (by name)
        {
            var rows = open.Where(r => r.ForId == p.Id).ToList();
            if (rows.Count > 0) list.Add(new BoardGroup("p-" + p.Id.ToString("N"), GroupKind.Person, Sorted(rows), Id: p.Id, Name: p.Name));
        }
        var rest = open.Where(r => r.ForId is not { } id || !people.Any(p => p.Id == id)).ToList();
        if (rest.Count > 0) list.Add(new BoardGroup("household", GroupKind.Household, Sorted(rest)));
        return list;
    }

    private static BoardRow[] Sorted(List<BoardRow> rows)
    {
        rows.Sort(BoardRow.Compare);
        return [.. rows];
    }
}
