using System.Globalization;
using Base.Core;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Every open item (B2 "All") as an explorer table (UI-17 to UI-22): ONE bar (search, kind and area as chips), rows of 34 px, a header that sorts (links), the state as a tag with icon and word, the day it is due, the row's "⋯" menu,
/// and a click on a row opens the item's panel beside the list (script; <c>?panel=&lt;id&gt;</c> writes it on the page without it, PAGE-01). The title is a link to the item's page. By title the list is paged by cursor (LIST-01);
/// another order reads the household's open items (up to <see cref="ListItems.SortCap"/>) and orders them (docs/DECISIONS.md, 2026-12-08).
/// </summary>
[Page("/items", "items.read")]
public sealed class ItemsPage(ListItems list, ListAreas areas, ReadItemRow readOne) : Page
{
    public const int Limit = 50;
    private ItemList _list = new(new Page<ItemRow>([], null), default);
    private AreaRow[] _areas = [];
    private Guid? _area;
    private string? _kind;
    private string _query = "";
    private (string Key, bool Descending) _sort = ("title", false);
    private bool _canWrite;
    private string _here = "/items";
    private ItemRow? _open;

    private static Column<ItemRow>[] Columns(DateOnly today) =>
    [
        new("items.col.title", static (ref Html h, ItemRow r) => { h.Text(r.Title); if (r.Time is { } at) { h.Text(" · "); Bits.Time(ref h, at); } }) { Link = static (ref Html h, ItemRow r) => h.SetUrl(Attr.Href, "/items/", r.Id), SortKey = "title", Wrap = true },
        new("items.col.repeats", static (ref Html h, ItemRow r) => Bits.Rule(ref h, r.Rule)) { From = ColumnFrom.M, PhoneHide = true },
        new("items.col.area", static (ref Html h, ItemRow r) => { if (r.AreaName is { } a) h.Text(a); else h.Text("–"); }) { From = ColumnFrom.M, PhoneHide = true, SortKey = "area" },
        new("items.col.whose", static (ref Html h, ItemRow r) => h.T(Bits.Whose(r.Household))) { From = ColumnFrom.L, PhoneHide = true },
        new("items.col.due", (ref Html h, ItemRow r) => { if (TodayPlan.Due(r) is { } due) h.ShortDate(due); else h.Text("–"); }) { SortKey = "due" },
        new("items.col.state", (ref Html h, ItemRow r) => State(ref h, r, today)) { SortKey = "state" },
    ];

    /// <summary>The state in words (UI-18): late, due today, planned, no day, paused.</summary>
    internal static void State(ref Html h, ItemRow r, DateOnly today)
    {
        switch (ListItems.Rank(r, today))
        {
            case 0: StateTag.Write(ref h, "blocked", "items.state.late", icon: Ic.Alert); break;
            case 1: StateTag.Write(ref h, "waiting", "items.state.today"); break;
            case 2: StateTag.Write(ref h, "ok", "items.state.planned", icon: Ic.Clock); break;
            case 4: StateTag.Write(ref h, "hidden", "items.state.paused", icon: Ic.Pause); break;
            default: StateTag.Write(ref h, "ok", "items.state.open", icon: Ic.CheckCircle); break;
        }
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _here = c.Here;
        _area = c.QueryGuid("area");
        _kind = c.Query("kind") is "chores" or "tasks" ? c.Query("kind") : null;
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        _sort = TableSort.Parse(c.Query("sort"), c.Query("dir"), ListItems.Sorts, "title", false);
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var result = await c.Run(list, new ItemsQuery(c.Query("after"), Limit, _area, _kind, _query.Length == 0 ? null : _query, _sort.Key, !_sort.Descending));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        // the panel the address asks for: the same service and permission as the panel's own part; another person's item shows no panel and no error
        if (c.QueryGuid(TablePanel<ItemRow>.Query) is { } openId && await c.Run(readOne, openId) is { Ok: true } one) _open = one.Value.Items.Items[0];
    }

    /// <summary>The address of the list with its filters, search and order kept; the table's own header links add the order, so a link to a header leaves <paramref name="withSort"/> off.</summary>
    private string Address(string? kind, Guid? area, string? after, bool withSort = true, bool withPanel = false)
    {
        var parts = new List<string>(6);
        if (kind is not null) parts.Add("kind=" + kind);
        if (area is { } a) parts.Add("area=" + a.ToString("D"));
        if (_query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_query));
        if (withSort && !_sort.Equals(("title", false))) parts.Add("sort=" + _sort.Key + "&dir=" + (_sort.Descending ? "desc" : "asc"));
        if (after is not null) parts.Add("after=" + Uri.EscapeDataString(after));
        if (withPanel && _open is { } o) parts.Add("panel=" + o.Id.ToString("D"));
        return parts.Count == 0 ? "/items" : "/items?" + string.Join('&', parts);
    }

    private static readonly TableMenu<ItemRow> MenuRead = new(static r => r.Id, MenuItem.Link("items.open_page", "/items/" + TableMenu<ItemRow>.IdMark, Ic.Eye));

    private static readonly TableMenu<ItemRow> MenuWrite = new(static r => r.Id,
        MenuItem.Link("items.open_page", "/items/" + TableMenu<ItemRow>.IdMark, Ic.Eye),
        MenuItem.Link("common.edit", "/items/" + TableMenu<ItemRow>.IdMark + "/edit", Ic.Edit),
        MenuItem.Link("later.title", "/items/" + TableMenu<ItemRow>.IdMark + "/later", Ic.Clock),
        MenuItem.Separator(),
        MenuItem.Link("common.delete", "/items/" + TableMenu<ItemRow>.IdMark + "/delete", Ic.Trash, danger: true));

    public override void Define(PageBody page)
    {
        page.Title("items.title");
        var filtered = _area is not null || _kind is not null || _query.Length > 0;
        IComponent empty = filtered
            ? new EmptyState(Ic.Search, "items.none.title", "items.none.text")
            : new EmptyState(Ic.List, "items.empty.title", "items.empty.text", _canWrite ? "/items/new" : null, "items.new");
        // the ONE bar (UI-20): the search keeps the filters and the order, the chips are the kind and then the areas (a row that swipes on a phone)
        List<(string, string)> keep = [];
        if (_kind is not null) keep.Add(("kind", _kind));
        if (_area is { } ar) keep.Add(("area", ar.ToString("D")));
        if (!_sort.Equals(("title", false))) { keep.Add(("sort", _sort.Key)); keep.Add(("dir", _sort.Descending ? "desc" : "asc")); }
        var chips = new List<Chip>(_areas.Length + 3)
        {
            new(Address(null, _area, null), "items.filter.all", On: _kind is null),
            new(Address("chores", _area, null), "items.filter.chores", On: _kind == "chores"),
            new(Address("tasks", _area, null), "items.filter.tasks", On: _kind == "tasks"),
        };
        foreach (var a in _areas) chips.Add(new Chip(Address(_kind, _area == a.Id ? null : a.Id, null), null, On: _area == a.Id, Text: a.Name, IconName: a.Icon));
        var head = new El(Tag.Div,
            new Toolbar("items.search", "/items") { SearchValue = _query, SearchPlaceholderKey = "items.search", Keep = keep },
            new Chips("items.filter.kind", [.. chips])).Class("table-bar-head");
        var shown = new El(Tag.Div,
            new Say(_list.Capped ? "items.shown_cut" : "table.shown", ("n", _list.Items.Items.Count.ToString(CultureInfo.InvariantCulture))),
            new Pager(_list.Items.Next is { } next ? Address(_kind, _area, next) : null)).Class("table-foot-row");
        var openId = _open?.Id;
        page.Add(new Table<ItemRow>(_list.Items.Items, Columns(_list.Today), "items.empty.title")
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
        });
        if (_open is { } entry) page.Add(ItemPanel.Build(entry, _list.Today, _canWrite, Address(_kind, _area, null), _here));
        if (_canWrite && _list.Items.Items.Count > 0) page.Add(new ActionBar(null, null, new LinkButton("/items/new", "items.new", ButtonKind.Primary) { IconName = Ic.Plus }) { Pill = true });
    }
}

/// <summary>
/// The panel of one item beside the list (UI-22): what it is in words and the buttons. ONE builder for two ways in: the list writes it when its address says <c>?panel=&lt;id&gt;</c> (no script), and
/// <see cref="ItemPanelPart"/> answers it as a fragment when a click on a row asks for it. Both read the item with the same service and the same permission.
/// </summary>
internal static class ItemPanel
{
    private sealed class Facts(ItemRow item, DateOnly today) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Dl); h.Class("facts"u8);
            h.Open(Tag.Dt); h.T("items.col.state"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); ItemsPage.State(ref h, item, today); h.Close(Tag.Dd);
            h.Open(Tag.Dt); h.T("items.col.repeats"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); Bits.Rule(ref h, item.Rule); h.Close(Tag.Dd);
            if (TodayPlan.Due(item) is { } due) { h.Open(Tag.Dt); h.T("items.col.due"); h.Close(Tag.Dt); h.Open(Tag.Dd); h.ShortDate(due); if (item.Time is { } at) { h.Text(" "); Bits.Time(ref h, at); } h.Close(Tag.Dd); }
            if (item.AreaName is { } area) { h.Open(Tag.Dt); h.T("items.col.area"); h.Close(Tag.Dt); h.Open(Tag.Dd); h.Text(area); h.Close(Tag.Dd); }
            h.Open(Tag.Dt); h.T("items.col.whose"); h.Close(Tag.Dt);
            h.Open(Tag.Dd); h.T(Bits.Whose(item.Household)); h.Close(Tag.Dd);
            if (item.AssigneeName is { } who) { h.Open(Tag.Dt); h.T("items.col.assignee"); h.Close(Tag.Dt); h.Open(Tag.Dd); h.Text(who); h.Close(Tag.Dd); }
            if (item.LastDoneOn is { } done) { h.Open(Tag.Dt); h.T("items.col.last"); h.Close(Tag.Dt); h.Open(Tag.Dd); h.ShortDate(done); h.Close(Tag.Dd); }
            h.Close(Tag.Dl);
        }
    }

    /// <param name="closeHref">The list without the panel: the address of the close link.</param>
    /// <param name="next">Where the done button's form returns to: the list with this panel open.</param>
    public static SidePanel Build(ItemRow item, DateOnly today, bool canWrite, string closeHref, string next)
    {
        IComponent? foot = null;
        var open = new LinkButton("/items/" + item.Id.ToString("D"), "items.open_page", canWrite ? ButtonKind.Quiet : ButtonKind.Primary) { IconName = Ic.Eye };
        if (canWrite)
        {
            var done = new Form($"/items/{item.Id:D}/done", new HiddenField("cid", Guid.CreateVersion7().ToString("D")), new HiddenField("next", next),
                new Button("item.done_today", ButtonKind.Primary) { IconName = Ic.Check }) { Layout = "" };
            foot = new El(Tag.Div, done, new LinkButton($"/items/{item.Id:D}/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit }, open).Class("cluster").Class("between");
        }
        else foot = open;
        return new SidePanel(closeHref, new Facts(item, today)) { Title = item.Title, Foot = foot };
    }
}

/// <summary>The panel of an item as a part: the answer to a click on a row of the list (script). The same permission as the list; another person's private item is not found (DATA-03, in <see cref="ReadItemRow"/>).</summary>
[Part("/items/{id:guid}/panel", "items.read")]
public sealed class ItemPanelPart(ReadItemRow read) : Part
{
    private ItemRow? _item;
    private DateOnly _today;
    private bool _canWrite;

    public override string? TitleKey => "items.title";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _item = result.Value.Items.Items[0];
        _today = result.Value.Today;
    }

    public override IComponent Define() => ItemPanel.Build(_item!, _today, _canWrite, "/items", "/items?panel=" + _item!.Id.ToString("D"));
}
