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
/// (a right click), a click on a row opens its panel beside the list (script; <c>?panel=&lt;id&gt;</c> writes it on the page without it, PAGE-01). What was done today stays, struck through. The pill at the bottom is "New", and with
/// rows chosen "Done, Move, Area, Person, Delete" (<see cref="BulkPage"/>). By title the list is paged by cursor (LIST-01); another order reads the household's items (up to <see cref="ListItems.SortCap"/>) and orders them.
/// </summary>
// PERF-04: 50 rows at about 2.5 kB: the tick circle is a form of its own with the session token, the check box of the bulk form, the seven columns of a computer and the second line and the state of a phone (the same facts twice, A11 and C7), so the page may write 140 kB
[Budget(Kb = 140)]
[Page("/items", "items.read")]
public sealed class ItemsPage(ListItems list, ListAreas areas, ReadItem readOne, ListPeople people) : Page
{
    public const int Limit = 50;
    private ItemList _list = new(new Page<ItemRow>([], null), default);
    private AreaRow[] _areas = [];
    private Guid? _area;
    private string? _kind;
    private string _query = "";
    private (string Key, bool Descending) _sort = ("due", false);
    private bool _canWrite;
    private string _here = "/items";
    private ItemView? _open;
    private ItemView? _edit;               // ?edit=<id>: the dialog of that item over the list
    private string? _new;                   // ?new=<kind>: the dialog of a new item over the list
    private PersonRow[] _people = [];
    private Guid _me;

    private static Column<ItemRow>[] Columns(DateOnly today, bool canWrite, string next) =>
    [
        new("items.col.title", (ref Html h, ItemRow r) => Title(ref h, r, today, canWrite, next)) { SortKey = "title", Wrap = true },
        new("items.col.kind", static (ref Html h, ItemRow r) => ItemCells.KindBadge(ref h, r)) { PhoneHide = true, SortKey = "kind", Width = ColumnWidth.Narrow },
        new("items.col.repeats", static (ref Html h, ItemRow r) => ItemCells.Progress(ref h, r)) { From = ColumnFrom.M, PhoneHide = true, Width = ColumnWidth.Medium },
        new("items.col.area", static (ref Html h, ItemRow r) => { if (r.AreaName is { } a) h.Text(a); else h.Text("–"); }) { From = ColumnFrom.Xl, PhoneHide = true, SortKey = "area", Width = ColumnWidth.Narrow },
        new("items.col.whose", static (ref Html h, ItemRow r) => ItemCells.Who(ref h, r)) { From = ColumnFrom.L, PhoneHide = true, SortKey = "who", Width = ColumnWidth.Narrow },
        new("items.col.due", (ref Html h, ItemRow r) => Due(ref h, r, today)) { PhoneHide = true, SortKey = "due", Width = ColumnWidth.Narrow },
        new("items.col.state", (ref Html h, ItemRow r) => State(ref h, r, today)) { SortKey = "state", State = true, PhoneHide = true },
    ];

    /// <summary>The tick circle (the base's <c>TickButton</c>: a post that leads back to the row) and the title as a link; a done row is struck through. Under it, on a phone only, the kind and who (two lines per entry, C7).</summary>
    private static void Title(ref Html h, ItemRow r, DateOnly today, bool canWrite, string next)
    {
        var done = ListItems.IsDone(r, today);
        h.Open(Tag.Span); h.Class("tick-cell"u8);
        Bits.RowId(ref h, r.Id);
        (string Name, string Value)[] title = [("title", r.Title)];
        if (canWrite && !done && !r.Paused && r.Holds is null) TickButton.Write(ref h, "/items/" + r.Id.ToString("D") + "/done", false, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)]);
        else { h.Open(Tag.Span); h.Class("tick-button"u8); h.Class("static"u8); if (done) h.Class("done"u8); h.Set(Attr.AriaHidden, "true"); Icon.Write(ref h, Ic.Check); h.Close(Tag.Span); }
        h.Open(Tag.A); h.Class("tick-main"u8); h.SetUrl(Attr.Href, "/items/", r.Id);
        h.Open(Tag.Span); h.Class("tick-title"u8); if (done) h.Class("done"u8); h.Text(r.Title); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("tick-sub"u8);
        h.T(ItemCells.KindKey(r));
        h.Text(" · "); if (r.AssigneeName is { } who) h.Text(who); else h.T(Bits.Whose(r.Household));
        h.Close(Tag.Span);
        h.Close(Tag.A);
        // on a phone the state stands at the right of the two lines (the column of a computer is hidden there)
        h.Open(Tag.Span); h.Class("tick-state"u8); State(ref h, r, today); h.Close(Tag.Span);
        h.Close(Tag.Span);
    }

    private static void Due(ref Html h, ItemRow r, DateOnly today)
    {
        if (ListItems.IsDone(r, today)) { h.Open(Tag.Span); h.Class("muted"u8); h.T("item.today_cap"); h.Close(Tag.Span); return; }
        if (TodayPlan.Due(r) is not { } due) { h.Text("–"); return; }
        var late = due < today && !r.Paused;
        if (late) { h.Open(Tag.Span); h.Class("late-text"u8); }
        h.ShortDate(due);
        if (r.Time is { } at) { h.Text(", "); Bits.Time(ref h, at); }
        if (late) h.Close(Tag.Span);
    }

    /// <summary>The state in words (UI-18): done today, late, due today, planned, no day, paused.</summary>
    internal static void State(ref Html h, ItemRow r, DateOnly today)
    {
        switch (ListItems.Rank(r, today))
        {
            case 5: StateTag.Write(ref h, "ok", "today.state.done", icon: Ic.CheckCircle); break;
            case 0: StateTag.Write(ref h, "blocked", "items.state.late", icon: Ic.Alert); break;
            case 1: StateTag.Write(ref h, "waiting", "items.state.today", icon: Ic.Clock); break;
            case 2: StateTag.Write(ref h, "ok", "items.state.planned", icon: Ic.Calendar); break;
            case 4: StateTag.Write(ref h, "hidden", "items.state.paused", icon: Ic.Pause); break;
            default: StateTag.Write(ref h, "ok", "items.state.open", icon: Ic.CheckCircle); break;
        }
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _here = c.Here;
        _area = c.QueryGuid("area");
        _kind = Array.IndexOf(ListItems.Kinds, c.Query("kind")) >= 0 ? c.Query("kind") : null;
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        _sort = TableSort.Parse(c.Query("sort"), c.Query("dir"), ListItems.Sorts, "due", false);
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var result = await c.Run(list, new ItemsQuery(c.Query("after"), Limit, _area, _kind, _query.Length == 0 ? null : _query, _sort.Key, !_sort.Descending));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        // the panel the address asks for: the same service and permission as the panel's own part; another person's item shows no panel and no error
        if (c.QueryGuid(TablePanel<ItemRow>.Query) is { } openId && await c.Run(readOne, openId) is { Ok: true } one) _open = one.Value;
        // the dialog over the list (the owner's mockup "New"): a new item or the change of one; without script it is the same page, as the panel is
        if (!_canWrite) return;
        _new = c.Query("new") is "task" or "chore" or "list" or "project" ? c.Query("new") : null;
        if (c.QueryGuid("edit") is { } editId && await c.Run(readOne, editId) is { Ok: true } edit) _edit = edit.Value;
        if (_new is null && _edit is null) return;
        _me = c.Caller?.UserId ?? Guid.Empty;
        var p = await c.Run(people, new Base.Service.None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
    }

    /// <summary>The address of the list with its filters, search and order kept; the table's own header links add the order, so a link to a header leaves <paramref name="withSort"/> off.</summary>
    private string Address(string? kind, Guid? area, string? after, bool withSort = true)
    {
        var parts = new List<string>(6);
        if (kind is not null) parts.Add("kind=" + kind);
        if (area is { } a) parts.Add("area=" + a.ToString("D"));
        if (_query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_query));
        if (withSort && !_sort.Equals(("due", false))) parts.Add("sort=" + _sort.Key + "&dir=" + (_sort.Descending ? "desc" : "asc"));
        if (after is not null) parts.Add("after=" + Uri.EscapeDataString(after));
        return parts.Count == 0 ? "/items" : "/items?" + string.Join('&', parts);
    }

    private static readonly TableMenu<ItemRow> MenuRead = new(static r => r.Id, MenuItem.Link("items.open_page", "/items/" + TableMenu<ItemRow>.IdMark, Ic.Eye)) { Button = false };

    private static readonly TableMenu<ItemRow> MenuWrite = new(static r => r.Id,
        MenuItem.Link("items.open_page", "/items/" + TableMenu<ItemRow>.IdMark, Ic.Eye),
        MenuItem.Link("common.edit", "/items?edit=" + TableMenu<ItemRow>.IdMark, Ic.Edit),
        MenuItem.Link("bulk.move", "/items/bulk/move?id=" + TableMenu<ItemRow>.IdMark, Ic.Calendar),
        MenuItem.Link("bulk.area", "/items/bulk/area?id=" + TableMenu<ItemRow>.IdMark, Ic.Grid),
        MenuItem.Link("bulk.person", "/items/bulk/person?id=" + TableMenu<ItemRow>.IdMark, Ic.User),
        MenuItem.Link("later.title", "/items/" + TableMenu<ItemRow>.IdMark + "/later", Ic.Clock),
        MenuItem.Separator(),
        MenuItem.Link("common.delete", "/items/bulk/delete?id=" + TableMenu<ItemRow>.IdMark, Ic.Trash, danger: true)) { Button = false };

    private static readonly TableSelection<ItemRow> Choose = new("/items/bulk", "id", static (ref Html h, ItemRow r) => h.SetValue(Attr.Value, r.Id),
        new BulkAction("bulk.done", "done", Ic.Check, ButtonKind.Primary), new BulkAction("bulk.move", "move", Ic.Calendar), new BulkAction("bulk.area", "area", Ic.Grid),
        new BulkAction("bulk.person", "person", Ic.User), new BulkAction("common.delete", "delete", Ic.Trash, ButtonKind.QuietDanger));

    public override void Define(PageBody page)
    {
        page.Title("items.title");
        h_summary(page);
        var filtered = _area is not null || _kind is not null || _query.Length > 0;
        IComponent empty = filtered
            ? new EmptyState(Ic.Search, "items.none.title", "items.none.text", Address(null, null, null, withSort: false), "items.none.clear")
            : new EmptyState(Ic.List, "items.empty.title", "items.empty.text", _canWrite ? "/items?new=task" : null, "items.new");
        // the ONE bar: the search keeps the filters and the order, then the kind and the area as chips with their numbers (a row that swipes on a phone)
        List<(string, string)> keep = [];
        if (_kind is not null) keep.Add(("kind", _kind));
        if (_area is { } ar) keep.Add(("area", ar.ToString("D")));
        if (!_sort.Equals(("due", false))) { keep.Add(("sort", _sort.Key)); keep.Add(("dir", _sort.Descending ? "desc" : "asc")); }
        var kinds = new List<Chip>(4);
        foreach (var k in ListItems.Kinds) kinds.Add(new Chip(Address(_kind == k ? null : k, _area, null), "items.kind." + k, _kind == k, Count: _list.Counts.Of(k)));
        var places = new List<Chip>(_areas.Length);
        foreach (var a in _areas) places.Add(new Chip(Address(_kind, _area == a.Id ? null : a.Id, null), null, _area == a.Id, Text: a.Name, Count: a.Items));
        var head = new El(Tag.Div,
            new Toolbar("items.search", "/items") { SearchValue = _query, SearchPlaceholderKey = "items.search", Keep = keep },
            new Chips("items.filter.kind", [.. kinds]) { ShowLabel = true },
            new Chips("items.filter.area", [.. places]) { ShowLabel = true }).Class("table-bar-head");
        var shown = new El(Tag.Div,
            new Say(_list.Capped ? "items.shown_cut" : "table.shown", ("n", _list.Items.Items.Count.ToString(CultureInfo.InvariantCulture))),
            new Pager(_list.Items.Next is { } next ? Address(_kind, _area, next) : null)).Class("table-foot-row");
        var openId = _open?.Item.Id;
        var back = Address(_kind, _area, null);
        if (_canWrite) page.Add(new TickInPlace());
        page.Add(new Table<ItemRow>(_list.Items.Items, Columns(_list.Today, _canWrite, _here), "items.empty.title")
        {
            LabelKey = "items.title",
            Explorer = true,
            Key = "items",
            Head = head,
            Foot = shown,
            Empty = empty,
            Sort = new TableSort(_sort.Key, _sort.Descending, Address(_kind, _area, null, withSort: false)),
            Panel = new TablePanel<ItemRow>("/items/", "/panel", static r => r.Id) { IsOpen = r => r.Id == openId },
            RowMenu = _canWrite ? MenuWrite : MenuRead,
            Selection = _canWrite ? Choose : null,
        });
        if (_open is { } entry && _edit is null) page.Add(ItemPanel.Build(entry, _canWrite, back, _here));
        if (_edit is { } mine) page.Add(ItemForm.Over("items.edit", "/items/" + mine.Item.Id.ToString("D") + "/edit", back, Form, _areas, mine, _people, _me, null));
        else if (_new is not null) page.Add(ItemForm.Over("items.new", "/items/new", back, Form, _areas, null, _people, _me, _new));
        if (_canWrite && _list.Items.Items.Count > 0)
            page.Add(new ActionBar(null, null, new LinkButton("/items?new=task", "items.new", ButtonKind.Primary) { IconName = Ic.Plus }) { Pill = true, SelectionForm = Choose.FormId, SelectionActions = Choose.PillActions() });
    }

    private void h_summary(PageBody page)
    {
        var late = 0;
        foreach (var r in _list.Items.Items) if (ListItems.Rank(r, _list.Today) == 0) late++;
        page.Add(new El(Tag.P, new Say("items.summary", ("n", _list.Counts.Of(null).ToString(CultureInfo.InvariantCulture)), ("late", late.ToString(CultureInfo.InvariantCulture)))).Class("muted").Class("day-line"));
    }
}

/// <summary>
/// The panel of one item beside the list (UI-22, the owner's mockup "All with the side window"): what it is (kind and state in words), the facts, for a chore the twelve months as squares, the last three completions and the buttons (done,
/// move, open, delete). ONE builder for two ways in: the list writes it when its address says <c>?panel=&lt;id&gt;</c> (no script), and <see cref="ItemPanelPart"/> answers it as a fragment when a click on a row asks for it. Both read the
/// item with the same service and the same permission.
/// </summary>
internal static class ItemPanel
{
    private sealed class Chips(ItemView v) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("panel-chips"u8);
            ItemCells.KindBadge(ref h, v.Item);
            ItemsPage.State(ref h, v.Item, v.Today);
            h.Close(Tag.Div);
        }
    }

    private sealed class Facts(ItemView v) : IComponent
    {
        private static void Row(ref Html h, string key) { h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt); h.Open(Tag.Dd); }

        public void Write(ref Html h)
        {
            var item = v.Item;
            h.Open(Tag.P); h.Class("section-label"u8); h.T("panel.facts"); h.Close(Tag.P);
            h.Open(Tag.Dl); h.Class("facts"u8);
            if (item.Kind == "chore") { Row(ref h, "items.col.repeats"); ItemCells.Progress(ref h, item); h.Close(Tag.Dd); }
            else if (item.Kind is "list" or "project") { Row(ref h, "panel.progress"); ItemCells.Progress(ref h, item); h.Close(Tag.Dd); }
            if (item.AreaName is { } area) { Row(ref h, "items.col.area"); h.Text(area); h.Close(Tag.Dd); }
            Row(ref h, "items.col.whose"); ItemCells.Who(ref h, item); h.Close(Tag.Dd);
            if (v.Due is { } due) { Row(ref h, "items.col.due"); h.ShortDate(due); if (item.Time is { } at) { h.Text(", "); Bits.Time(ref h, at); } h.Close(Tag.Dd); }
            if (item.Minutes is { } min) { Row(ref h, "panel.size"); h.T("panel.minutes", [("n", min)]); h.Close(Tag.Dd); }
            if (item.Kind == "chore")
            {
                Row(ref h, "item.last_done");
                if (v.Last is { } last) { var ago = v.Today.DayNumber - last.DoneOn.DayNumber; if (ago <= 0) h.T("item.today"); else if (ago == 1) h.T("item.yesterday"); else h.Plural("item.ago", ago); if (last.DoneByName is { } by) { h.Text(", "); h.Text(by); } }
                else h.T("item.never");
                h.Close(Tag.Dd);
                Row(ref h, "item.last_30"); h.Plural("item.times", v.Last30); if (v.UsualGap is { } g) { h.Text(", "); h.T("panel.gap", [("n", (int)Math.Round(g, MidpointRounding.AwayFromZero))]); } h.Close(Tag.Dd);
            }
            h.Close(Tag.Dl);
        }
    }

    private sealed class Months(MonthSquare[] months) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.P); h.Class("section-label"u8); h.T("panel.months"); h.Close(Tag.P);
            new MonthSquares(months).Write(ref h);
        }
    }

    private sealed class Recent(CompletionRow[] rows) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.P); h.Class("section-label"u8); h.T("item.history"); h.Close(Tag.P);
            h.Open(Tag.Ul); h.Class("history panel-history"u8);
            foreach (var k in rows)
            {
                h.Open(Tag.Li);
                h.Open(Tag.Span); h.Class("history-main"u8);
                Icon.Write(ref h, Ic.CheckCircle);
                h.Open(Tag.Span); if (k.DoneByName is { } by) h.T("panel.did", "name", by); else h.T("row.done_gone"); h.Close(Tag.Span);
                h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("muted small"u8); h.ShortDate(k.DoneOn); if (k.Source == "tap") { h.Text(", "); h.Clock(k.DoneAt); } h.Close(Tag.Span);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
    }

    /// <param name="closeHref">The list without the panel: the address of the close link.</param>
    /// <param name="next">Where the done button's form returns to: the list with this panel open.</param>
    public static SidePanel Build(ItemView v, bool canWrite, string closeHref, string next)
    {
        var item = v.Item;
        var id = item.Id.ToString("D");
        var body = new List<IComponent> { new Chips(v), new Facts(v) };
        if (item.Kind == "chore" && v.Months is { } months) body.Add(new Months(months));
        if (v.History.Length > 0) body.Add(new Recent(v.History.Length > 3 ? v.History[..3] : v.History));
        var open = new LinkButton("/items/" + id, "items.open_page", canWrite ? ButtonKind.Quiet : ButtonKind.Primary) { IconName = Ic.External };
        IComponent foot = open;
        if (canWrite)
        {
            var parts = new List<IComponent>(4);
            if (!ListItems.IsDone(item, v.Today) && !item.Paused && item.Holds is null)
                parts.Add(new Form($"/items/{id}/done", new HiddenField("cid", Guid.CreateVersion7().ToString("D")), new HiddenField("next", next), new Button("bulk.done", ButtonKind.Primary) { IconName = Ic.Check }) { Layout = "" });
            parts.Add(new LinkButton("/items/bulk/move?id=" + id, "bulk.move", ButtonKind.Quiet) { IconName = Ic.Calendar });
            parts.Add(open);
            if (item.Household || v.Mine) parts.Add(new LinkButton("/items/bulk/delete?id=" + id, "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
            foot = new El(Tag.Div, [.. parts]).Class("cluster").Class("panel-foot");
        }
        return new SidePanel(closeHref, [.. body]) { Title = item.Title, Foot = foot };
    }
}

/// <summary>The panel of an item as a part: the answer to a click on a row of the list (script). The same permission as the list; another person's private item is not found (DATA-03, in <see cref="ReadItemRow"/>).</summary>
[Part("/items/{id:guid}/panel", "items.read")]
public sealed class ItemPanelPart(ReadItem read) : Part
{
    private ItemView? _v;
    private bool _canWrite;

    public override string? TitleKey => "items.title";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
    }

    public override IComponent Define() => ItemPanel.Build(_v!, _canWrite, "/items", "/items?panel=" + _v!.Item.Id.ToString("D"));
}
