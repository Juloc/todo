using System.Globalization;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Pages;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The board of the tasks: overdue, today, tomorrow, the rest of this week, later, without a day. From 900 px the groups stand side by side as columns that scroll for themselves, below as one list (app.css).
/// A group without a row is left out, today always stays. The rows are the base's <see cref="TaskRow"/>: the area, the day or time and the person under the title, the star at the end.
/// Nothing stands twice: every open row falls into exactly one group (<see cref="Split"/>). The same board stands in the tabs of "Bereiche" and "Personen" (<see cref="Only"/>), and "Alle" of the areas shows a column per area (<see cref="Groups"/>).
/// </summary>
internal sealed class OneList : IComponent
{
    public required BoardView Board { get; init; }
    public required Guid Me { get; init; }
    public bool CanWrite { get; init; }
    public Guid[] Persons { get; init; } = [];
    public Guid[] Areas { get; init; } = [];
    public Guid[] Labels { get; init; } = [];
    public string Query { get; init; } = "";
    public bool Important { get; init; }

    /// <summary>The page shows what is done (<c>?show=done</c>, <see cref="DoneList"/>): the address carries it.</summary>
    public bool ShowDone { get; init; }

    /// <summary>"Status" stands on "Ruht": only what lies in resting areas.</summary>
    public bool ShowRest { get; init; }

    public HashSet<string> More { get; init; } = [];
    public TidyState Tidy { get; init; } = new(null, 0, 0, 0, 0);

    /// <summary>The page the board stands on: the list, "Bereiche" or "Personen".</summary>
    public string Path { get; init; } = "/";

    /// <summary>The chosen tab of "Bereiche" or "Personen" as it stands in the address (<c>?t=</c>); null: the page's first.</summary>
    public string? Tab { get; init; }

    /// <summary>The rows of the tab; null: all.</summary>
    public Func<BoardRow, bool>? Only { get; init; }

    /// <summary>A tab says the area or the person already, so the rows do not.</summary>
    public bool HideArea { get; init; }

    public bool HidePerson { get; init; }

    /// <summary>One column per group instead of the days ("Bereiche", tab "Alle"): the columns of a computer, on a phone the groups under one another with their first five.</summary>
    public IReadOnlyList<Group>? Groups { get; init; }

    public sealed record Group(string Tab, IComponent Mark, string? Name, Func<BoardRow, bool> Has, IComponent? Key = null);

    /// <summary>A group on a phone shows this many, then "all n".</summary>
    private const int PhoneGroup = 5;

    private bool InTab => Path != "/";

    /// <summary>The rows the filters let through.</summary>
    public IEnumerable<BoardRow> Filter() => Board.Rows.Where(Passes);

    public bool Filtered => Query.Length > 0 || Persons.Length > 0 || Areas.Length > 0 || Labels.Length > 0 || Important || ShowRest;

    public List<(string Name, string Value)> Parts()
    {
        var parts = new List<(string, string)>();
        if (Tab is not null) parts.Add(("t", Tab));
        if (ShowDone) parts.Add(("show", "done"));
        if (ShowRest) parts.Add(("show", "rest"));
        if (Query.Length > 0) parts.Add(("q", Query));
        if (Important) parts.Add(("important", "1"));
        foreach (var p in Persons) parts.Add(("person", p.ToString("D")));
        foreach (var a in Areas) parts.Add(("area", a.ToString("D")));
        foreach (var l in Labels) parts.Add(("label", l.ToString("D")));
        return parts;
    }

    public static string Address(string path, IEnumerable<(string Name, string Value)> parts)
    {
        var query = string.Join('&', parts.Select(p => p.Name + "=" + Uri.EscapeDataString(p.Value)));
        return query.Length == 0 ? path : path + "?" + query;
    }

    public string Here => Address(Path, Parts());

    /// <summary>The colour an area is shown in: its own, else one from its place in the order.</summary>
    public static int Color(BoardArea[] areas, int at) => at < 0 ? 0 : areas[at].Color ?? at % 10;

    private bool Passes(BoardRow r) =>
        (Persons.Length == 0 || Persons.Contains(r.ForId ?? Guid.Empty)) && (Areas.Length == 0 || (r.AreaId is { } a && Areas.Contains(a)))
        && (!Important || r.Item.Priority == 1);

    /// <summary>The order in a group: the day, then the important ones, then as in every list.</summary>
    public static int Order(BoardRow a, BoardRow b)
    {
        var d = (a.Due ?? DateOnly.MaxValue).CompareTo(b.Due ?? DateOnly.MaxValue);
        if (d != 0) return d;
        d = (a.Item.Priority != 1).CompareTo(b.Item.Priority != 1);
        return d != 0 ? d : BoardRow.Compare(a, b);
    }

    public sealed record Sections(BoardRow[] Older, BoardRow[] Today, BoardRow[] Tomorrow, BoardRow[] Week, BoardRow[] Later, BoardRow[] NoDay);

    /// <summary>"This week" is what is left of the calendar week (Monday to Sunday) after tomorrow; overdue stands with the newest first.</summary>
    public static Sections Split(IEnumerable<BoardRow> rows, DateOnly today)
    {
        var sunday = today.AddDays(6 - ((int)today.DayOfWeek + 6) % 7);
        List<BoardRow> older = [], now = [], tomorrow = [], week = [], later = [], none = [];
        foreach (var r in rows)
            (r.Due is not { } due ? none : due < today ? older : due == today ? now : due == today.AddDays(1) ? tomorrow : due <= sunday ? week : later).Add(r);
        older.Sort((a, b) => a.Due == b.Due ? Order(a, b) : b.Due!.Value.CompareTo(a.Due!.Value));
        now.Sort(Order); tomorrow.Sort(Order); week.Sort(Order); later.Sort(Order); none.Sort(Order);
        return new([.. older], [.. now], [.. tomorrow], [.. week], [.. later], [.. none]);
    }

    private enum When { Old, Today, Tomorrow, Week, Later, NoDay, Any }

    // the group whose head holds "Aufräumen" on a phone: what is overdue, else what has no day
    private When _tidyAt;

    public void Write(ref Html h)
    {
        h.Use("c/TaskSheet.js");
        h.Use("p/Board.js");
        if (Groups is not null) { Columns(ref h); return; }
        var s = Split(Filter().Where(r => Only is null || Only(r)), Board.Today);
        if (CanWrite && !InTab && !Filtered && Tidy.Run is not null) new El(Tag.Ul, new TidyRow(Tidy, Here)).Class("tdb-run").Write(ref h);
        // a choice shows only the groups that have something in them
        var total = s.Older.Length + s.Today.Length + s.Tomorrow.Length + s.Week.Length + s.Later.Length + s.NoDay.Length;
        if ((InTab || Filtered) && total == 0)
        {
            new EmptyState(Ic.CheckCircle, Query.Length > 0 ? "list.none" : "list.empty_here") { Compact = true }.Write(ref h);
            return;
        }
        // the number of columns is said up front: while a long page still arrives, the first columns have their width
        var columns = 0;
        foreach (var there in (ReadOnlySpan<bool>)[s.Older.Length > 0, !(Filtered || InTab) || s.Today.Length > 0, s.Tomorrow.Length > 0, s.Week.Length > 0, s.Later.Length > 0, s.NoDay.Length > 0])
            if (there) columns++;
        Begin(ref h, "tdb-n" + N(columns));
        _tidyAt = s.Older.Length > 0 ? When.Old : When.NoDay;
        if (s.Older.Length > 0) Column(ref h, When.Old, new T("list.overdue"), null, s.Older.Length, s.Older, "older");
        // a phone opens at today (app.css): what follows it is at least a screen high, so today can stand at the top
        h.Open(Tag.Div); h.Class("tdb-rest"u8);
        if (!(Filtered || InTab) || s.Today.Length > 0) Column(ref h, When.Today, new T("fmt.today"), InTab ? null : new DayText(Board.Today, weekday: false), InTab ? s.Today.Length : null, s.Today, null);
        if (s.Tomorrow.Length > 0) Column(ref h, When.Tomorrow, new T("fmt.tomorrow"), InTab ? null : new T(Weekday(Board.Today.AddDays(1))), InTab ? s.Tomorrow.Length : null, s.Tomorrow, null);
        if (s.Week.Length > 0) Column(ref h, When.Week, new T("list.week"), null, InTab ? s.Week.Length : null, s.Week, null);
        if (s.Later.Length > 0) Column(ref h, When.Later, new T("list.later"), null, s.Later.Length, s.Later, "later");
        if (s.NoDay.Length > 0) Column(ref h, When.NoDay, new T("board.noday"), null, s.NoDay.Length, s.NoDay, "noday");
        h.Close(Tag.Div);
        End(ref h);
    }

    // columns side by side are a row that may be wider than the window: the base's keys at its ends and its soft edge (Swipe.js), beside the heads, so no card lies under a key
    private static void Begin(ref Html h, string kind)
    {
        h.Open(Tag.Div); h.Class("tdb-frame"u8);
        h.Open(Tag.Div); h.Class("board"u8); h.Class("swipe"u8); h.Class("cols"u8); h.Class(kind);
    }

    private static void End(ref Html h)
    {
        h.Open(Tag.BSwipe); h.Close(Tag.BSwipe);
        h.Close(Tag.Div);
        new RowEnds().Write(ref h);
        h.Close(Tag.Div);
    }

    private int InColumn(BoardRow a, BoardRow b)
    {
        int Part(BoardRow r) => r.Due is not { } due ? 3 : due == Board.Today ? 0 : due < Board.Today ? 1 : 2;
        var part = Part(a);
        var d = part.CompareTo(Part(b));
        if (d != 0) return d;
        return part == 1 && a.Due != b.Due ? b.Due!.Value.CompareTo(a.Due!.Value) : Order(a, b);
    }

    private const int Few = 4;

    private void Columns(ref Html h)
    {
        var open = Filter().ToArray();
        var columns = Groups!.Select(g => (Group: g, Rows: open.Where(g.Has).ToArray())).Where(c => c.Rows.Length > 0 || c.Group.Key is not null).ToArray();
        if (columns.Length == 0)
        {
            new EmptyState(Ic.CheckCircle, Query.Length > 0 ? "list.none" : "list.empty_here") { Compact = true }.Write(ref h);
            return;
        }
        // a few columns share the width, many have one of their own and the next one is cut
        Begin(ref h, columns.Length <= Few ? "tdb-groups tdb-few tdb-n" + N(columns.Length) : "tdb-groups");
        foreach (var (group, rows) in columns)
        {
            Array.Sort(rows, InColumn);
            h.Open(Tag.Section); h.Class("tdb-col"u8); h.Set(Attr.Id, "g-" + group.Tab);
            h.Open(Tag.Div); h.Class("tdb-head"u8);
            group.Mark.Write(ref h);
            h.Open(Tag.H2); if (group.Name is { } name) h.Text(name); else new T("areas.none").Write(ref h); h.Close(Tag.H2);
            h.Open(Tag.Small); h.Text(N(rows.Length)); h.Close(Tag.Small);
            group.Key?.Write(ref h);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("tdb-scroll"u8); h.Set(Attr.Data("col"), group.Tab);
            var shown = rows.Length <= TodayPage.Stretch ? rows : rows[..TodayPage.Stretch];
            Rows(ref h, shown, When.Any);
            var all = Address(Path, Parts().Where(p => p.Name != "t").Prepend(("t", group.Tab)));
            if (rows.Length > PhoneGroup)
                new El(Tag.A, new Say("list.all_n", ("n", N(rows.Length)))).Class(rows.Length > shown.Length ? "tdb-more" : "tdb-more tdb-phone").Set(Attr.Href, all).Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Section);
        }
        End(ref h);
    }

    private void Column(ref Html h, When when, IComponent title, IComponent? sub, int? count, BoardRow[] rows, string? cut)
    {
        var id = when switch { When.Old => "older", When.Today => "today", When.Tomorrow => "tomorrow", When.Week => "week", When.Later => "later", _ => "noday" };
        h.Open(Tag.Section); h.Class("tdb-col"u8); if (when == When.Old) h.Class("tdb-old"u8); if (when == When.Today) h.Class("tdb-today"u8); h.Set(Attr.Id, id);
        h.Open(Tag.Div); h.Class("tdb-head"u8);
        h.Open(Tag.H2); title.Write(ref h); h.Close(Tag.H2);
        if (sub is not null) { h.Open(Tag.Small); sub.Write(ref h); h.Close(Tag.Small); }
        if (count is { } n) { h.Open(Tag.Small); h.Text(N(n)); h.Close(Tag.Small); }
        // a phone has no room for it in the top bar: it stands with what is overdue
        if (CanWrite && !ShowRest && when == _tidyAt) TidyRow.Opener(Here).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("tdb-scroll"u8); h.Set(Attr.Data("col"), id);
        var shown = cut is null || More.Contains(cut) || rows.Length <= TodayPage.Stretch ? rows : rows[..TodayPage.Stretch];
        Rows(ref h, shown, when);
        if (shown.Length < rows.Length) MoreLink(ref h, cut!, rows.Length - shown.Length);
        if (when == When.Today && rows.Length == 0) new El(Tag.P, new T("list.today_empty")).Class("muted").Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    private void MoreLink(ref Html h, string what, int left)
    {
        var parts = Parts(); parts.Add(("more", what));
        new El(Tag.A, new Say("list.more", ("n", N(left)))).Class("tdb-more").Set(Attr.Href, Address(Path, parts) + "#" + what).Write(ref h);
    }

    private void Rows(ref Html h, BoardRow[] rows, When when)
    {
        if (rows.Length == 0) return;
        h.Open(Tag.Ul); h.Class("tdb-rows"u8);
        foreach (var r in rows) Row(ref h, r, when);
        h.Close(Tag.Ul);
    }

    private void Row(ref Html h, BoardRow r, When when)
    {
        var item = r.Item;
        var id = item.Id.ToString("D");
        var cell = new TickCell(item.Title, Window(item.Id, Here), "/items/" + id + "/done", "row.tick")
        {
            Fields = [("cid", Guid.CreateVersion7().ToString("D")), ("next", Here)],
            Meta = Meta(h.Texts, h.Context.Zone, r, when),
            AnchorId = TaskCell.Anchor(item.Id),
            SwapParts = Swaps.Board,
            Mark = item.Paused ? Ic.Clock : item.Holds == "project" ? Ic.Folder : CanWrite ? null : Ic.CheckCircle,
            Dialog = true,
        };
        // the star's place is always there, so every row has the same columns
        var star = new El(Tag.Div).Class("tdb-star");
        if (CanWrite && item.StepOf == 0)
        {
            var on = item.Priority == 1;
            if (on) star.Class("on");
            star.Add(new Form("/items/" + id + "/star", new HiddenField("on", on ? "0" : "1"), new HiddenField("next", Here),
                new Button(on ? "list.unstar" : "list.star", ButtonKind.Quiet) { IconName = "star", IconOnly = true }) { SwapParts = Swaps.Board, Layout = "line" });
        }
        new TaskRow(cell, star).Write(ref h);
    }

    private static string Window(Guid item, string here) => "/items/" + item.ToString("D") + "/window?from=" + Uri.EscapeDataString(here);

    private TickPart[] Meta(TextSet texts, TimeZoneInfo zone, BoardRow r, When when)
    {
        var item = r.Item;
        var parts = new List<TickPart>(6);
        var at = Array.FindIndex(Board.Areas, a => a.Id == r.AreaId);
        if (at >= 0 && !HideArea && Groups is null) parts.Add(new(Board.Areas[at].Name, Board.Areas[at].Icon, TickPartKind.Label, Color(Board.Areas, at)));
        // the group says the day where it is one day; else the row says it
        if (r.Due is { } due)
        {
            if (when == When.Old) parts.Add(new(Bits.Day(texts.Format, due, Board.Today), Kind: TickPartKind.Late));
            else if (when == When.Week) parts.Add(new(PlainText.Of(texts, Weekday(due))));
            else if (when == When.Later) parts.Add(new(Bits.Day(texts.Format, due, Board.Today)));
            else if (when == When.Any)
            {
                // a column of an area holds every day, so the row says it
                var days = due.DayNumber - Board.Today.DayNumber;
                parts.Add(days < 0 ? new(Bits.Day(texts.Format, due, Board.Today), Kind: TickPartKind.Late)
                    : new(days == 0 ? PlainText.Of(texts, "item.today") : days == 1 ? PlainText.Of(texts, "list.tomorrow_word") : days < 7 ? PlainText.Of(texts, Weekday(due)) : Bits.Day(texts.Format, due, Board.Today)));
            }
        }
        if (item.Time is { } time) parts.Add(new(time.ToString("H:mm", CultureInfo.InvariantCulture)));
        if (item.Minutes is { } minutes) parts.Add(new(PlainText.Of(texts, "list.minutes", ("n", N(minutes)))));
        if (item.Paused) parts.Add(new(PlainText.Of(texts, "item.paused")));
        if (item.StepOf > 0 && item.StepNo > 0)
        {
            var step = PlainText.Of(texts, "kind.step_of", ("n", N(item.StepNo)), ("of", N(item.StepOf)));
            parts.Add(new(item.Under is { } project ? step + " · " + project : step));
        }
        else if (item.Holds == "checklist" && item.LinesTotal > 0) parts.Add(new(PlainText.Of(texts, "board.n_of", ("n", N(item.LinesDone)), ("of", N(item.LinesTotal)))));
        else if (item.Rule is not null) parts.Add(new(item.Rotates ? PlainText.Of(texts, "today.rotates") : Bits.RuleWords(texts, item.Rule)));
        Person();
        foreach (var label in Board.RowLabels.Where(l => l.ItemId == item.Id).Take(3)) parts.Add(new(label.Name));
        foreach (var slot in Board.Slots.Where(x => x.ItemId == item.Id).Take(1)) parts.Add(new(PlainText.Of(texts, "row.planned") + " " + Slots.PlannedAt(texts.Format, zone, slot.Span, Board.Today)));
        return [.. parts];

        void Person()
        {
            if (!HidePerson && r.ForId is { } who && who != Me) parts.Add(new(r.ForName ?? Array.Find(Board.People, p => p.Id == who)?.Name ?? ""));
        }
    }

    internal static string Weekday(DateOnly day) => "fmt.weekday_long." + (((int)day.DayOfWeek + 6) % 7 + 1).ToString(CultureInfo.InvariantCulture);

    internal static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private sealed class DayText(DateOnly day, bool weekday) : IComponent
    {
        public void Write(ref Html h)
        {
            if (weekday) { new T(Weekday(day)).Write(ref h); h.Text(", "); }
            h.ColumnDate(day);
        }
    }
}

