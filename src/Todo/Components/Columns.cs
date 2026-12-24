using System.Globalization;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The columns of the four lists, one component for all of them: the base's <see cref="GroupColumns"/> with a <see cref="TaskRow"/> per row (the ring, the title as a link to the task's window, the calm line, an avatar for another person) and
/// "Erledigt" as the foot. A checklist is ticked like any item; a project is not. A row does not say what its column says.
/// </summary>
/// <param name="view">What the page read.</param>
/// <param name="groups">The columns (<see cref="BoardGroups"/>).</param>
/// <param name="by">What the columns are made by.</param>
/// <param name="here">The list's own address: a tick and every act of the window lead back to it.</param>
/// <param name="tidy">The row of "Aufräumen" (<see cref="TidyRow"/>), or null: the first row of the column of what is late, else of the first column that holds something late.</param>
internal sealed class Columns(BoardView view, BoardGroup[] groups, GroupBy by, string here, Guid me, bool canWrite, IComponent? tidy = null) : IComponent
{
    private const int MaxLabels = 3;

    private readonly ILookup<Guid, ItemLabel> _labels = view.RowLabels.ToLookup(l => l.ItemId);
    private readonly Dictionary<Guid, SlotSpan> _slots = view.Slots.ToDictionary(s => s.ItemId, s => s.Span);
    private readonly HashSet<Guid> _openIds = [.. view.Rows.Where(r => r.Done is null).Select(r => r.Item.Id)];

    public void Write(ref Html h)
    {
        var open = new List<ColumnGroup>();
        ColumnGroup? foot = null;
        var first = tidy is null ? null : Array.Find(groups, g => g.Kind == GroupKind.Late)
            ?? Array.Find(groups, g => g.Kind != GroupKind.Done && Array.Exists(g.Rows, r => r.LateDays > 0)) ?? Array.Find(groups, g => g.Kind != GroupKind.Done);
        foreach (var g in groups)
        {
            var lead = ReferenceEquals(g, first) ? 1 : 0;
            var rows = new IComponent[g.Rows.Length + lead];
            if (lead == 1) rows[0] = tidy!;
            for (var k = 0; k < g.Rows.Length; k++) rows[k + lead] = new Row(this, g, g.Rows[k]);
            var column = Column(ref h, g, rows);
            if (g.Kind == GroupKind.Done) foot = column; else open.Add(column);
        }
        new GroupColumns("board.label", open) { Foot = foot, Fill = true }.Write(ref h);
    }

    private ColumnGroup Column(ref Html h, BoardGroup g, IComponent[] rows)
    {
        // a day within the week is named by its weekday with the date beside it, as the draft does; a later one by its date alone
        var weekday = g.Kind == GroupKind.Day && g.Day!.Value.DayNumber - view.Today.DayNumber is > 1 and < 7;
        var (title, sub) = g.Kind switch
        {
            GroupKind.Late => (new T("today.g.late"), null),
            GroupKind.Today => (new T("fmt.today"), (IComponent?)new ShortDay(g.Day!.Value)),
            GroupKind.Tomorrow => (new T("fmt.tomorrow"), new ShortDay(g.Day!.Value)),
            GroupKind.Day => weekday ? ((IComponent)new T(Weekday(g.Day!.Value)), new ShortDay(g.Day!.Value)) : (new ShortDay(g.Day!.Value), null),
            GroupKind.Week => (new T("today.week"), null),
            GroupKind.NextWeek => (new T("board.nextweek"), null),
            GroupKind.Later => (new T("board.later"), null),
            GroupKind.NoDay => (new T("board.noday"), null),
            GroupKind.NoArea => (new T("board.noarea"), null),
            GroupKind.Household => (new T("row.household"), null),
            GroupKind.Done => (new T("today.g.done"), null),
            _ => ((IComponent)new Text(g.Name ?? ""), (IComponent?)null),
        };
        return new ColumnGroup(g.Key, title, rows)
        {
            Sub = sub,
            Lead = g.Kind == GroupKind.Person ? Face(g.Id!.Value, g.Name!) : null,
            Count = g.Rows.Length,
            Danger = g.Kind == GroupKind.Late,
            EmptyKey = g.Kind is GroupKind.Today or GroupKind.Tomorrow ? "board.none" : null,
            Add = canWrite && g.Kind is not (GroupKind.Late or GroupKind.Done) ? Plus(g, me, Name(h.Texts, g)) : null,
        };
    }

    /// <summary>
    /// The "+" of a column. Without script a link to the form of a new item with the column in its address: the day, the area, and for whom ("mine", "household" for Haushalt, else the person), so the form makes what the sheet would
    /// make and never shares what stays private there; with script it opens the quick-add sheet with the day, the area or the person of the column set (QuickAdd.js reads the data of the box around it).
    /// </summary>
    private static IComponent Plus(BoardGroup g, Guid me, string name)
    {
        var day = g.AddDay is { } d ? Days.Text(d) : "";
        var who = g.Kind == GroupKind.Household ? ForWhom.HouseholdValue : g.Kind == GroupKind.Person && g.Id != me ? g.Id!.Value.ToString("D") : ForWhom.MineValue;
        var area = g.Kind == GroupKind.Area ? "&area=" + g.Id!.Value.ToString("D") : "";
        var link = new LinkButton("/items/new?kind=task" + (day.Length > 0 ? "&day=" + day : "") + "&who=" + who + area, "board.new", ButtonKind.Quiet) { IconName = Ic.Plus, IconOnly = true, Mini = true };
        var box = new El(Tag.Span, link).Set(Attr.Data("qa-add"), day).Set(Attr.Data("qa-name"), name);
        if (g.Kind == GroupKind.Area) box.Set(Attr.Data("qa-area"), g.Id!.Value.ToString("D"));
        if (g.Kind == GroupKind.Person) box.Set(Attr.Data("qa-person"), g.Id!.Value.ToString("D"));
        if (g.Kind == GroupKind.Household) box.Set(Attr.Data("qa-household"), "1");
        return box;
    }

    /// <summary>The column's name as its head says it, for the title of the sheet its "+" opens.</summary>
    private string Name(TextSet texts, BoardGroup g) => g.Kind switch
    {
        GroupKind.Today => PlainText.Of(texts, "fmt.today"),
        GroupKind.Tomorrow => PlainText.Of(texts, "fmt.tomorrow"),
        GroupKind.Day => DayName(texts, g.Day!.Value),
        GroupKind.Week => PlainText.Of(texts, "today.week"),
        GroupKind.NextWeek => PlainText.Of(texts, "board.nextweek"),
        GroupKind.Later => PlainText.Of(texts, "board.later"),
        GroupKind.NoDay => PlainText.Of(texts, "board.noday"),
        GroupKind.NoArea => PlainText.Of(texts, "board.noarea"),
        GroupKind.Household => PlainText.Of(texts, "row.household"),
        _ => g.Name ?? "",
    };

    private IComponent Face(Guid person, string name)
    {
        var at = Array.FindIndex(view.People, p => p.Id == person);
        return new Avatar(name) { Size = AvatarSize.Small, Cat = Tone(at), Label = name };
    }

    private static readonly int[] Tones = [1, 3, 6, 5, 0, 4, 2, 8, 7, 9];

    /// <summary>The avatar colour of the person at this place among the household's people: no two of the first ten share one.</summary>
    internal static int Tone(int at) => at < 0 ? 0 : Tones[at % Tones.Length];

    private sealed class ShortDay(DateOnly day) : IComponent
    {
        public void Write(ref Html h) => h.ColumnDate(day);
    }

    private sealed class Row(Columns all, BoardGroup group, BoardRow row) : IComponent
    {
        public void Write(ref Html h)
        {
            var item = row.Item;
            var done = row.Done is not null;
            var id = item.Id.ToString("D");
            var mark = all.Mark(row);
            var cell = new TickCell(item.Title, "/items/" + id + "/window?from=" + Uri.EscapeDataString(all.Here), "/items/" + id + "/done", "row.tick")
            {
                Tone = TaskCell.Tone(item.Priority),
                Done = done,
                DoneAction = row.Done is { } c ? "/completions/" + c.Id.ToString("D") + "/remove" : null,
                DoneLabelKey = "row.untick",
                Fields = done ? [("next", all.Here)] : [("cid", Guid.CreateVersion7().ToString("D")), ("next", all.Here)],
                Meta = all.Meta(h.Texts, h.Context.Zone, group, row),
                AnchorId = done && all.IsOpen(item.Id) ? "done-" + row.Done!.Id.ToString("D") : TaskCell.Anchor(item.Id),
                SwapParts = Swaps.Board,
                Mark = mark,
                Calm = true,
                Dialog = true,
            };
            new TaskRow(cell, all.End(row)).Write(ref h);
        }
    }

    private string Here => here;

    private bool IsOpen(Guid item) => _openIds.Contains(item);

    /// <summary>The icon in the place of the ring of a row that cannot be ticked (no write right, paused or a project), or null for the ring.</summary>
    private string? Mark(BoardRow r)
    {
        if (r.Done is not null) return canWrite ? null : Ic.CheckCircle;
        if (r.Item.Paused) return Ic.Clock;
        if (r.Item.Holds == "project") return Ic.Folder;
        return canWrite ? null : Ic.CheckCircle;
    }

    private IComponent? End(BoardRow r) =>
        by == GroupBy.Person && r.Done is null || r.ForId is not { } who || who == me ? null
        : Face(who, r.ForName ?? Array.Find(view.People, p => p.Id == who)?.Name ?? "");

    private TickPart[] Meta(TextSet texts, TimeZoneInfo zone, BoardGroup g, BoardRow r)
    {
        var item = r.Item;
        var parts = new List<TickPart>(6);
        if (r.Done is null && r.Due is { } due && g.Kind is not (GroupKind.Today or GroupKind.Tomorrow or GroupKind.Day))
            parts.Add(new(DayName(texts, due), Kind: r.LateDays > 0 ? TickPartKind.Late : TickPartKind.Plain));
        if (r.Done is null && item.Time is { } time) parts.Add(new(time.ToString("HH:mm", CultureInfo.InvariantCulture), Kind: TickPartKind.Accent));
        if (by != GroupBy.Area && item.AreaName is { } area) parts.Add(new(area));
        if (r.Done is not null) return [.. parts];
        if (item.Paused) parts.Add(new(PlainText.Of(texts, "item.paused")));
        if (item.StepOf > 0 && item.StepNo > 0)
        {
            var step = PlainText.Of(texts, "kind.step_of", ("n", N(item.StepNo)), ("of", N(item.StepOf)));
            parts.Add(new(item.Under is { } project ? step + " · " + project : step));
        }
        else if (item.Holds == "checklist" && item.LinesTotal > 0) parts.Add(new(PlainText.Of(texts, "board.n_of", ("n", N(item.LinesDone)), ("of", N(item.LinesTotal)))));
        else if (item.Rule is not null) parts.Add(new(item.Rotates ? PlainText.Of(texts, "today.rotates") : Bits.RuleWords(texts, item.Rule)));
        foreach (var label in _labels[item.Id].Take(MaxLabels)) parts.Add(new(label.Name));
        if (_slots.TryGetValue(item.Id, out var slot)) parts.Add(new(PlainText.Of(texts, "row.planned") + " " + Slots.PlannedAt(texts.Format, zone, slot, view.Today)));
        if (item.Google) parts.Add(new("Google"));
        return [.. parts];
    }

    private string DayName(TextSet texts, DateOnly day)
    {
        if (day == view.Today) return PlainText.Of(texts, "fmt.today");
        if (day == view.Today.AddDays(1)) return PlainText.Of(texts, "fmt.tomorrow");
        if (day == view.Today.AddDays(-1)) return PlainText.Of(texts, "fmt.yesterday");
        if (day.DayNumber - view.Today.DayNumber is > 1 and < 7) return PlainText.Of(texts, Weekday(day));
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Column(b, day, texts.Format)]);
    }

    private static string Weekday(DateOnly day) => "fmt.weekday_long." + (((int)day.DayOfWeek + 6) % 7 + 1).ToString(CultureInfo.InvariantCulture);

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}
