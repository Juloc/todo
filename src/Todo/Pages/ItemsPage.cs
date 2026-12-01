using Base.Core;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>Every open item by title (B2 "All"): filters by kind (chores, tasks) and by area as links, one page by cursor (LIST-01), the next due day of each, "New" in the bar.</summary>
[Page("/items", "items.read")]
public sealed class ItemsPage(ListItems list, ListAreas areas) : Page
{
    public const int Limit = 50;
    private ItemList _list = new(new Page<ItemRow>([], null), default);
    private AreaRow[] _areas = [];
    private Guid? _area;
    private string? _kind;
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _area = c.QueryGuid("area");
        _kind = c.Query("kind") is "chores" or "tasks" ? c.Query("kind") : null;
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var result = await c.Run(list, new ItemsQuery(c.Query("after"), Limit, _area, _kind));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    private string Address(string? kind, Guid? area, string? after)
    {
        var parts = new List<string>(3);
        if (kind is not null) parts.Add("kind=" + kind);
        if (area is { } a) parts.Add("area=" + a.ToString("D"));
        if (after is not null) parts.Add("after=" + Uri.EscapeDataString(after));
        return parts.Count == 0 ? "/items" : "/items?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        page.Title("items.title").Layout("narrow stack");
        page.Add(new Capsule("items.filter.kind",
            new NavLink(Address(null, _area, null), "items.filter.all", Current: _kind is null),
            new NavLink(Address("chores", _area, null), "items.filter.chores", Current: _kind == "chores"),
            new NavLink(Address("tasks", _area, null), "items.filter.tasks", Current: _kind == "tasks")));
        if (_areas.Length > 0)
        {
            var links = new NavLink[_areas.Length + 1];
            links[0] = new NavLink(Address(_kind, null, null), "items.filter.every_area", Current: _area is null);
            for (var i = 0; i < _areas.Length; i++) links[i + 1] = new NavLink(Address(_kind, _areas[i].Id, null), "items.filter.area", Current: _area == _areas[i].Id, IconName: _areas[i].Icon);
            page.Add(new AreaLinks(_areas, links));
        }
        if (_list.Items.Items.Count == 0)
            page.Add(_area is null && _kind is null
                ? new EmptyState(Ic.List, "items.empty.title", "items.empty.text", _canWrite ? "/items/new" : null, "items.new")
                : new EmptyState(Ic.Search, "items.none.title", "items.none.text"));
        else page.Add(new Rows(_list.Items.Items, _list.Today));
        page.Add(new Pager(_list.Items.Next is { } next ? Address(_kind, _area, next) : null));
        if (_canWrite && _list.Items.Items.Count > 0) page.Add(new ActionBar(null, null, new LinkButton("/items/new", "items.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }

    /// <summary>The areas as a row of links (the names are data, so they are written as text, not as keys).</summary>
    private sealed class AreaLinks(AreaRow[] areas, NavLink[] links) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Nav); h.Class("area-links"u8); h.AttrT(Attr.AriaLabel, "items.filter.areas");
            for (var i = 0; i < links.Length; i++)
            {
                h.Open(Tag.A); h.Class("chip"u8); h.Set(Attr.Href, links[i].Href);
                if (links[i].Current) h.Set(Attr.AriaCurrent, "page");
                if (i == 0) h.T("items.filter.every_area");
                else { Icon.Write(ref h, areas[i - 1].Icon); h.Text(areas[i - 1].Name); }
                h.Close(Tag.A);
            }
            h.Close(Tag.Nav);
        }
    }

    /// <summary>The rows: the title (a link), how it comes back or its day, the area, household or mine, and when it is due next.</summary>
    private sealed class Rows(IReadOnlyList<ItemRow> rows, DateOnly today) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("list lines item-list"u8);
            foreach (var r in rows)
            {
                h.Open(Tag.A); h.Class("row"u8); h.SetUrl(Attr.Href, "/items/", r.Id); Bits.RowId(ref h, r.Id);
                h.Open(Tag.Span); h.Class("row-main"u8);
                h.Open(Tag.Span); h.Class("row-title"u8); h.Text(r.Title); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("row-sub"u8);
                Bits.Rule(ref h, r.Rule);
                if (r.AreaName is { } area) { h.Text(" · "); h.Text(area); }
                h.Text(" · "); h.T(Bits.Whose(r.Household));
                h.Close(Tag.Span);
                h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("row-end"u8);
                if (r.Paused) Badge.Write(ref h, "item.paused", "");
                else if (TodayPlan.Due(r) is { } due)
                {
                    if (due < today) { h.Open(Tag.Span); h.Class("late-text"u8); h.Plural("row.late", today.DayNumber - due.DayNumber); h.Close(Tag.Span); }
                    else if (due == today) Badge.Write(ref h, "item.due_today", "accent");
                    else h.On(new DateTimeOffset(due.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));
                }
                h.Close(Tag.Span);
                h.Close(Tag.A);
            }
            h.Close(Tag.Div);
        }
    }
}
