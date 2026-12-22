using System.Globalization;
using Base.Core;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// All (B2) as the Explorer (the owner's mockups, 2026-12-09): ONE bar (search, the kind and the area as chips with their numbers), a tick circle per row that completes it, a column of check boxes that chooses rows (script: shift-click
/// chooses a range; without script they are plain check boxes of a form), the kind in words, how it comes back or how far it is, the area, who it is for, the day it is due and the state in words. A header that sorts (links), the row's menu
/// (a right click), a click on a row opens the item's own page (UI-22). What was done today stays, struck through. The pill at the bottom is "New", and with
/// rows chosen "Done, Move, Area, Person, Delete" (<see cref="BulkPage"/>). By title the list is paged by cursor (LIST-01); another order reads the household's items (up to <see cref="ListItems.SortCap"/>) and orders them.
/// </summary>
// PERF-04: 50 rows at about 2.5 kB: the tick circle is a form of its own with the session token, the check box of the bulk form, the seven columns of a computer and the second line and the state of a phone (the same facts twice, A11 and C7), so the page may write 140 kB
// the rows' labels and the label chips are one more trip (ReadRowExtras), so the page may make four trips
[Budget(Kb = 140, Calls = 4, Trips = 5)]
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
        return Columns(today, canWrite, next, from, labels);
    }

    private static Column<ItemRow>[] Columns(DateOnly today, bool canWrite, string next, string from, RowLabels labels) =>
    [
        new("items.col.title", (ref Html h, ItemRow r) => Title(ref h, r, today, canWrite, next, from, labels)) { SortKey = "title", Wrap = true },
        new("items.col.due", (ref Html h, ItemRow r) => Due(ref h, r, today)) { PhoneHide = true, SortKey = "due" },
        new("items.col.area", static (ref Html h, ItemRow r) => { if (r.AreaName is { } a) h.Text(a); else h.Text("–"); }) { PhoneHide = true, SortKey = "area" },
        new("items.col.whose", static (ref Html h, ItemRow r) => ItemCells.Who(ref h, r)) { PhoneHide = true, SortKey = "who" },
    ];

    /// <summary>The ring (the base's <c>TickButton</c>, coloured by the priority) and the title as a link; a done row is struck through. Under it, on a phone only, the meta line (<see cref="RowMeta"/>).</summary>
    private static void Title(ref Html h, ItemRow r, DateOnly today, bool canWrite, string next, string from, RowLabels labels)
    {
        var done = ListItems.IsDone(r, today);
        h.Open(Tag.Span); h.Class("tick-cell"u8); h.Class(TodayTable.Priority(r.Priority));
        Bits.RowId(ref h, r.Id);
        (string Name, string Value)[] title = [("title", r.Title)];
        if (canWrite && !done && !r.Paused && r.Holds is null) TickButton.Write(ref h, "/items/" + r.Id.ToString("D") + "/done", false, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)], Swaps.All, swapFocus: r.Id.ToString("D"));
        else { h.Open(Tag.Span); h.Class("tick-button"u8); h.Class("static"u8); if (done) h.Class("done"u8); h.Set(Attr.AriaHidden, "true"); Icon.Write(ref h, Ic.Check); h.Close(Tag.Span); }
        h.Open(Tag.A); h.Class("tick-main"u8); h.SetUrl(Attr.Href, "/items/", r.Id, from);
        h.Open(Tag.Span); h.Class("tick-title"u8); if (done) h.Class("done"u8); h.Text(r.Title); h.Close(Tag.Span);
        if (r.Rule is not null && !done) { h.Open(Tag.Span); h.Class("tick-rule"u8); Icon.Write(ref h, Ic.Refresh); h.Close(Tag.Span); }
        if (!done) labels.WriteChips(ref h, r.Id);
        if (!done)
        {
            var due = TodayPlan.Due(r);
            var late = due is { } d && d < today && !r.Paused ? today.DayNumber - d.DayNumber : 0;
            RowMeta.Write(ref h, r, RowMeta.Parts(r, late, r.AssigneeName, due, labels.For(r.Id), labels.Slot(r.Id)), today);
        }
        h.Close(Tag.A);
        h.Close(Tag.Span);
    }

    private static void Due(ref Html h, ItemRow r, DateOnly today)
    {
        if (ListItems.IsDone(r, today)) { h.Open(Tag.Span); h.Class("muted"u8); h.T("item.today"); h.Close(Tag.Span); return; }
        if (TodayPlan.Due(r) is not { } due) { h.Text("–"); return; }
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

    private static readonly TableMenu<ItemRow> MenuRead = new(static r => r.Id, MenuItem.Link("items.open_page", "/items/" + TableMenu<ItemRow>.IdMark, Ic.Eye)) { Button = false };

    private TableMenu<ItemRow> MenuWrite(string back) => new(static r => r.Id,
        MenuItem.Link("items.open_page", "/items/" + TableMenu<ItemRow>.IdMark, Ic.Eye),
        MenuItem.Link("common.edit", "/items/" + TableMenu<ItemRow>.IdMark + "/edit", Ic.Edit, dialog: true),
        MenuItem.Link("bulk.move", "/items/bulk/move?id=" + TableMenu<ItemRow>.IdMark + BulkIds.NextPart(back), Ic.Calendar, dialog: true),
        MenuItem.Link("bulk.area", "/items/bulk/area?id=" + TableMenu<ItemRow>.IdMark + BulkIds.NextPart(back), Ic.Grid, dialog: true),
        MenuItem.Link("bulk.person", "/items/bulk/person?id=" + TableMenu<ItemRow>.IdMark + BulkIds.NextPart(back), Ic.User, dialog: true),
        MenuItem.Link("later.title", "/items/" + TableMenu<ItemRow>.IdMark + "/later", Ic.Clock, dialog: true),
        MenuItem.Separator(),
        MenuItem.Post("common.delete", "/items/bulk", Ic.Trash, true, ("do", "delete"), ("id", TableMenu<ItemRow>.IdMark), ("next", TableMenu<ItemRow>.HereMark))) { Button = false };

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
        // the ONE bar: the search keeps the filters and the order, then the kind and the area as chips with their numbers (a row that swipes on a phone)
        List<(string, string)> keep = [];
        if (_kind is not null) keep.Add(("kind", _kind));
        if (_area is { } ar) keep.Add(("area", ar.ToString("D")));
        if (_label is { } kl) keep.Add(("label", kl.ToString("D")));
        if (!_sort.Equals(("due", false))) { keep.Add(("sort", _sort.Key)); keep.Add(("dir", _sort.Descending ? "desc" : "asc")); }
        var kinds = new List<Chip>(4);
        foreach (var k in ListItems.Kinds) kinds.Add(new Chip(Address(_kind == k ? null : k, _area, null), "items.kind." + k, _kind == k, Count: _list.Counts.Of(k)));
        var places = new List<Chip>(_areas.Length);
        foreach (var a in _areas) places.Add(new Chip(Address(_kind, _area == a.Id ? null : a.Id, null), null, _area == a.Id, Text: a.Name, Count: _list.AreaCounts is { } counts && counts.TryGetValue(a.Id, out var shownHere) ? shownHere : 0));
        var tags = new List<Chip>(_labels.Length);
        foreach (var l in _labels) tags.Add(new Chip(Address(_kind, _area, _label == l.Id ? null : l.Id, null), null, _label == l.Id, Text: l.Name, Count: l.Items));
        var head = new El(Tag.Div,
            new Toolbar("items.search", "/items") { SearchValue = _query, SearchPlaceholderKey = "items.search", Keep = keep },
            new Chips("items.filter.kind", [.. kinds]) { ShowLabel = true },
            new Chips("items.filter.area", [.. places]) { ShowLabel = true },
            tags.Count > 0 ? new Chips("items.filter.label", [.. tags]) { ShowLabel = true } : new El(Tag.Span)).Class("table-bar-head");
        var shown = new El(Tag.Div,
            new Say(_list.Capped ? "items.shown_cut" : "table.shown", ("n", _list.Items.Items.Count.ToString(CultureInfo.InvariantCulture))),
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
            RowMenu = _canWrite ? MenuWrite(back) : MenuRead,
            Selection = _canWrite ? choose : null,
        }));
        // the main action opens the quick-add sheet (the same as Today, ENTSCHEIDUNGEN 21.12.: in the top bar, never a loose button); the full form of a new item is the second action, behind the "⋮"
        var newItem = new LinkButton("/items/new", "items.new_full", ButtonKind.Tonal) { IconName = Ic.Edit, Dialog = true };
        if (_canWrite && _list.Items.Items.Count == 0) page.Add(new ActionBar(null, null, QuickAdd.Opener(), newItem));
        if (_canWrite && _list.Items.Items.Count > 0)
            page.Add(new ActionBar(null, null, QuickAdd.Opener(), newItem) { Pill = true, InHeadWide = true, SelectionForm = choose.FormId, SelectionActions = choose.PillActions() });
    }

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
