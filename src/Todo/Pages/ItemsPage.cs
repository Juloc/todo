using System.Globalization;
using Base.Core;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// All (B2) as the Explorer (the owner's mockups, 2026-12-09): ONE bar (search, kind, area and label as the base's filters), a tick circle per row that completes it, a column of check boxes that chooses rows (script: shift-click
/// chooses a range; without script they are plain check boxes of a form), the kind in words, how it comes back or how far it is, the area, who it is for, the day it is due and the state in words. A header that sorts (links), the row's icons on a computer and its menu, a click on a row opens the item's own page (UI-22). What was done today stays, struck through. The pill at the bottom is "New", and with
/// rows chosen "Done, Move, Area, Person, Delete" (<see cref="BulkPage"/>). By title the list is paged by cursor (LIST-01); another order reads the household's items (up to <see cref="ListItems.SortCap"/>) and orders them.
/// </summary>
// PERF-04 (2026-12-23: every row also carries the icons to move and delete, each with its own token): 50 rows at about 2.5 kB: the tick circle is a form of its own with the session token, the check box of the bulk form, the seven columns of a computer and the second line and the state of a phone (the same facts twice, A11 and C7), so the page may write 140 kB
// the rows' labels and the label chips are one more trip (ReadRowExtras), so the page may make four trips
[Budget(Kb = 240, Calls = 4, Trips = 5)]
[Page("/items", "items.read")]
public sealed class ItemsPage(ListItems list, ListAreas areas, ReadRowExtras readExtras, TodoBadges badges, ReadToday readToday, ReadItemRow readRow) : Page
{
    public const int Limit = 50;
    private ItemList _list = new(new Page<ItemRow>([], null), default);
    private AreaRow[] _areas = [];
    private Guid? _area;
    private Guid? _label;
    private LabelRow[] _labels = [];
    private RowLabels _rowLabels = RowLabels.None;
    private string? _kind;
    private string _query = "";
    private (string Key, bool Descending) _sort = ("due", false);
    private bool _canWrite;
    private IComponent? _added;      // ?added=<id>: the item the add bar just made, shown as on Today
    private string _here = "/items";
    private CaptureWords _words = CaptureWords.None;

    private static Column<ItemRow>[] Columns(DateOnly today, bool canWrite, string next, RowLabels labels)
    {
        var from = "?from=" + Uri.EscapeDataString(next);      // a row opens the item's own page; the way back leads to this list with its filters
        return
        [
            new("items.col.title", (ref Html h, ItemRow r) => Title(ref h, r, today, canWrite, next, from, labels)) { SortKey = "title", Wrap = true },
            new("items.col.due", (ref Html h, ItemRow r) => { Due(ref h, r, today); if (ListItems.IsDone(r, today)) return; ItemCells.Paused(ref h, r); ItemCells.First(ref h, r); ItemCells.Slot(ref h, labels.Slot(r.Id), today, TodayPlan.Due(r)); }) { PhoneHide = true, SortKey = "due", Width = ColumnWidth.Medium, Wrap = true },
            new("items.col.area", static (ref Html h, ItemRow r) => { if (r.AreaName is { } a) h.Text(a); else h.Text("–"); }) { PhoneHide = true, SortKey = "area", Width = ColumnWidth.Narrow },
            // on a narrow table (a tablet) this column goes first, so the title keeps its room; the item's page says it
            new("items.col.whose", static (ref Html h, ItemRow r) => ItemCells.Who(ref h, r)) { PhoneHide = true, SortKey = "who", Width = ColumnWidth.Narrow, Priority = ColumnPriority.Medium },
            new("item.f.labels", (ref Html h, ItemRow r) => ItemColumns.Labels(ref h, r, labels)) { PhoneHide = true, From = ColumnFrom.L, Width = ColumnWidth.Medium },
            new("items.col.repeats", static (ref Html h, ItemRow r) => ItemColumns.Repeats(ref h, r, sayTurn: r.AssigneeName is not null)) { PhoneHide = true, From = ColumnFrom.Xl, Wrap = true },
        ];
    }

    /// <summary>The base's tick cell (the ring, its tone by priority, the title as a link; a done row is struck through), one line on a computer's wide table, the meta line (<see cref="RowMeta"/>) on a phone. Every row has the ring, as on Today: a checklist, a project and a paused item are done by hand like any item, a done row takes its tick back. Only a person who may not write sees plain icons, in every row.</summary>
    private static void Title(ref Html h, ItemRow r, DateOnly today, bool canWrite, string next, string from, RowLabels labels)
    {
        var done = ListItems.IsDone(r, today);
        var id = r.Id.ToString("D");
        TickPart[] meta = [];
        if (!done)
        {
            var due = TodayPlan.Due(r);
            var late = due is { } d && d < today && !r.Paused ? today.DayNumber - d.DayNumber : 0;
            meta = RowMeta.Ticks(h.Texts, h.Context.Zone, r, RowMeta.Parts(r, late, r.AssigneeName, due, labels.For(r.Id), labels.Slot(r.Id)), today);
        }
        else if (r.AreaName is not null) meta = RowMeta.Ticks(h.Texts, h.Context.Zone, r, RowMeta.Parts(r, 0, null).Where(p => p.Kind == MetaKind.Area).ToList(), today);      // as on Today
        if (!canWrite || (done && r.DoneId is null))
        {
            TaskCell.Static(ref h, Ic.CheckCircle, r.Title, "/items/" + id + from, done, meta, TaskCell.Anchor(r.Id));
            return;
        }
        new TickCell(r.Title, "/items/" + id + from, "/items/" + id + "/done", "row.tick")
        {
            Tone = TaskCell.Tone(r.Priority),
            Done = done,
            DoneAction = r.DoneId is { } was && done ? "/completions/" + was.ToString("D") + "/remove" : null,
            DoneLabelKey = "row.untick",
            Fields = done ? [("next", next)] : [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)],
            Meta = meta,
            AnchorId = TaskCell.Anchor(r.Id),
            SwapParts = Swaps.All,
            Compact = true,
        }.Write(ref h);
    }

    private static void Due(ref Html h, ItemRow r, DateOnly today)
    {
        if (ListItems.IsDone(r, today)) { h.Open(Tag.Span); h.Class("muted"u8); h.T("item.today"); h.Close(Tag.Span); return; }
        if (TodayPlan.Due(r) is not { } due) { if (!r.Paused && r.Priority != 1) h.Text("–"); return; }
        var late = due < today && !r.Paused;
        if (late) { h.Open(Tag.Span); h.Class("late-text"u8); }
        h.ShortDate(due);
        if (r.Time is { } at) { h.Text(", "); Bits.Time(ref h, at); }
        if (late) h.Close(Tag.Span);
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _here = c.Here;
        _area = c.QueryGuid("area");
        _label = c.QueryGuid("label");
        _kind = Array.IndexOf(ListItems.Kinds, c.Query("kind")) >= 0 ? c.Query("kind") : null;
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        _sort = TableSort.Parse(c.Query("sort"), c.Query("dir"), ListItems.Sorts, "due", false);
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var result = await c.Run(list, new ItemsQuery(c.Query("after"), Limit, _area, _kind, _query.Length == 0 ? null : _query, _sort.Key, !_sort.Descending, _label));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        await badges.Ensure(c, readToday);      // the menu's counts follow a delete, a move or a change in place (F10)
        var extras = await RowLabels.Read(c, readExtras, _list.Items.Items.Select(r => r.Id), list: true, words: _canWrite);      // the rows' labels and the filter chips' labels in one call
        _rowLabels = RowLabels.Of(extras.Labels, extras.Slots);
        _labels = extras.List;
        _words = extras.Words;
        if (_canWrite) _added = await CapturedLine.Read(c, readRow);
    }

    /// <summary>The address of the list with its filters, search and order kept; the table's own header links add the order, so a link to a header leaves <paramref name="withSort"/> off.</summary>
    private string Address(string? kind, Guid? area, string? after, bool withSort = true) => Address(kind, area, _label, after, withSort);

    private string Address(string? kind, Guid? area, Guid? label, string? after, bool withSort = true)
    {
        var parts = new List<string>(6);
        if (kind is not null) parts.Add("kind=" + kind);
        if (area is { } a) parts.Add("area=" + a.ToString("D"));
        if (label is { } lb) parts.Add("label=" + lb.ToString("D"));
        if (_query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_query));
        if (withSort && !_sort.Equals(("due", false))) parts.Add("sort=" + _sort.Key + "&dir=" + (_sort.Descending ? "desc" : "asc"));
        if (after is not null) parts.Add("after=" + Uri.EscapeDataString(after));
        return parts.Count == 0 ? "/items" : "/items?" + string.Join('&', parts);
    }

    /// <summary>The bar's form leads to <c>?next=</c>, the list with its filters, so every act lands where the person was.</summary>
    private static TableSelection<ItemRow> ChooseFor(string back) => new("/items/bulk?" + BulkIds.NextPart(back)[1..], "id", static (ref Html h, ItemRow r) => h.SetValue(Attr.Value, r.Id),
        new BulkAction("bulk.done", "done", Ic.Check, ButtonKind.Primary), new BulkAction("bulk.move", "move", Ic.Calendar), new BulkAction("bulk.area", "area", Ic.Grid),
        new BulkAction("bulk.person", "person", Ic.User), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger));

    public override void Define(PageBody page)
    {
        page.Title("items.title");
        h_summary(page);
        var back = Address(_kind, _area, null);      // the list as it is (filters, search, order), where the add bar and the bulk acts lead back to
        var choose = ChooseFor(back);
        var filtered = _area is not null || _label is not null || _kind is not null || _query.Length > 0;
        IComponent empty = filtered
            ? new EmptyState(Ic.Search, "items.none.title", "items.none.text", Address(null, null, null, null, withSort: false), "items.none.clear")
            : new EmptyState(Ic.List, "items.empty.title", "items.empty.text", _canWrite ? "/items/new" : null, "items.new");
        // the ONE bar (the base's FilterBar): the search and the kind, area and label as choices; every filter lives in the address
        List<(string, string)> keep = [];
        if (!_sort.Equals(("due", false))) { keep.Add(("sort", _sort.Key)); keep.Add(("dir", _sort.Descending ? "desc" : "asc")); }
        var kinds = new List<Choice> { new("", "items.filter.all") };
        foreach (var k in ListItems.Kinds) kinds.Add(new Choice(k, "items.kind." + k));
        var places = new List<Choice> { new("", "items.filter.every_area") };
        foreach (var a in _areas) places.Add(new Choice(a.Id.ToString("D"), "", Text: a.Name));
        var filters = new List<FilterItem>
        {
            FilterItem.Select("kind", "items.filter.kind", [.. kinds], _kind ?? ""),
            FilterItem.Select("area", "items.filter.area", [.. places], _area?.ToString("D") ?? ""),
        };
        if (_labels.Length > 0)
            filters.Add(FilterItem.Select("label", "items.filter.label", [new("", "items.filter.all"), .. _labels.Select(l => new Choice(l.Id.ToString("D"), "", Text: l.Name))], _label?.ToString("D") ?? ""));
        var head = new FilterBar("items.search", "/items", [.. filters]) { SearchValue = _query, SearchPlaceholderKey = "items.search", Keep = keep };
        var shown = !_list.Capped && _list.Items.Next is null ? null : new El(Tag.Div,
            _list.Capped ? new Say("items.shown_cut", ("n", N(_list.Items.Items.Count))) : new Text(""),      // how many there are stands at the top
            new Pager(_list.Items.Next is { } next ? Address(_kind, _area, next) : null)).Class("table-foot-row");
        if (_canWrite) { page.Add(new QuickAdd(back, _words)); }      // the sheet the main action opens, leading back here with the new item shown
        if (_added is not null) page.Add(_added);
        page.Add(new SwapPart("items-list", new Table<ItemRow>(_list.Items.Items, Columns(_list.Today, _canWrite, _here, _rowLabels), "items.empty.title")
        {
            LabelKey = "items.title",
            Explorer = true,
            Key = "items",
            Head = head,
            Foot = shown,
            Empty = empty,
            Sort = new TableSort(_sort.Key, _sort.Descending, Address(_kind, _area, null, withSort: false)),
            RowMenu = RowDo.Menu<ItemRow>(static r => r.Id, _canWrite, back),
            Actions = _canWrite ? (ref Html h, ItemRow r) => RowDo.Icons(ref h, r.Id, ListItems.IsDone(r, _list.Today), back) : null,
            Selection = _canWrite ? choose : null,
        }));
        // the main action opens the quick-add sheet (the same as Today, ENTSCHEIDUNGEN 21.12.: in the top bar, never a loose button); the full form of a new item is the second action, behind the "⋮"
        var newItem = QuickAdd.FullForm();
        if (_canWrite && _list.Items.Items.Count == 0) page.Add(new ActionBar(null, null, QuickAdd.Opener(), newItem));
        if (_canWrite && _list.Items.Items.Count > 0)
            page.Add(new ActionBar(null, null, QuickAdd.Opener(), newItem) { Pill = true, InHeadWide = true, SelectionForm = choose.FormId, SelectionActions = choose.PillActions() });
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private void h_summary(PageBody page)
    {
        var n = _list.Counts.Of(null).ToString(CultureInfo.InvariantCulture);
        var l = _list.Late.ToString(CultureInfo.InvariantCulture);
        // under a filter the head counts what is shown ("2 of 21"), not all (F33)
        var narrowed = HeadCount.Narrowed(_area is not null, _label is not null, _kind is not null, _query.Length > 0);
        var say = narrowed ? new Say("items.summary_of", ("shown", HeadCount.Shown(_list.Items.Items.Count, _list.Items.Next is not null)), ("n", n), ("late", l)) : new Say("items.summary", ("n", n), ("late", l));
        page.Add(new El(Tag.P, say).Class("muted").Class("day-line").Set(Swap.PartAttr, "items-sum"));
    }
}
