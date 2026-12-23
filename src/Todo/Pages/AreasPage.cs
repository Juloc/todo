using Base.Ui;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>The areas: the household's (anyone may add or remove one) and the person's own; a dialog (<see cref="AreaNewPage"/>) adds one. Removing an area keeps its items, without an area.</summary>
[Page("/settings/areas", "items.read")]
public sealed class AreasPage(ListAreas areas) : Page
{
    private AreaRow[] _areas = [];
    private bool _canWrite;
    private string? _sortKey, _sortDir;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("areas.write");
        _sortKey = c.Query("sort"); _sortDir = c.Query("dir");
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
    }

    // the columns that sort (UI-17): the small list is ordered here, from the rows the service gave; the key is checked against this list
    private static readonly string[] Sorts = ["name", "whose", "items"];

    private Column<AreaRow>[] Columns =>
    [
        new("areas.col.name", _canWrite
            ? static (ref Html h, AreaRow a) => NameCell.Write(ref h, new Icon(a.Icon), new Text(a.Name), "/settings/areas/" + a.Id.ToString("D"), dialog: true)
            : static (ref Html h, AreaRow a) => NameCell.Write(ref h, new Icon(a.Icon), new Text(a.Name))) { SortKey = "name" },
        new("areas.col.whose", static (ref Html h, AreaRow a) => h.T(Components.Bits.Whose(a.Household))) { SortKey = "whose" },
        new("areas.col.items", static (ref Html h, AreaRow a) => h.Plural("areas.items", a.Items)) { SortKey = "items", End = true },
    ];

    public override void Define(PageBody page)
    {
        page.Title("areas.title").Sub("areas.sub").Layout("narrow stack");
        var sort = TableSort.Parse(_sortKey, _sortDir, Sorts, "name", false);
        var rows = (AreaRow[])_areas.Clone();
        Array.Sort(rows, (x, y) =>
        {
            var d = sort.Key switch
            {
                "whose" => x.Household.CompareTo(y.Household),
                "items" => x.Items.CompareTo(y.Items),
                _ => string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase),
            };
            if (d == 0) d = string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase);
            return sort.Descending ? -d : d;
        });
        page.Add(new Table<AreaRow>(rows, Columns, "areas.empty.title")
        {
            LabelKey = "areas.title",
            Explorer = true,
            Key = "areas",
            Empty = new EmptyState(Ic.Inbox, "areas.empty.title", "areas.empty.text"),
            Sort = new TableSort(sort.Key, sort.Descending, "/settings/areas"),
        });
        // the form to add is a dialog of its own, opened by the page's main action
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/settings/areas/new", "areas.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>
/// An icon and a name in a table cell, the ONE place of <c>.cell-icon</c> (areas, labels, the rows of a list that cannot be ticked): the icon stands in the room of a tick ring, so every name starts at the same edge. With <c>href</c> the name is a link
/// (<c>dialog</c>: over the page), <c>sub</c> stands under it.
/// </summary>
internal static class NameCell
{
    public static void Write(ref Html h, IComponent? icon, IComponent name, string? href = null, bool dialog = false, IComponent? sub = null, string? anchor = null)
    {
        h.Open(Tag.Div); h.Class("cell-icon"u8);
        if (anchor is not null) h.Set(Attr.Id, anchor);
        icon?.Write(ref h);
        h.Open(Tag.Div);
        if (href is not null)
        {
            h.Open(Tag.A); h.Set(Attr.Href, href);
            if (dialog) { h.Use("c/DialogHost.js"); h.Flag(Attr.DataDialog); }
            name.Write(ref h);
            h.Close(Tag.A);
        }
        else name.Write(ref h);
        sub?.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>Adding an area, as a dialog over the list (decision 483).</summary>
[Page("/settings/areas/new", "areas.write", MaxBody = 4096)]
public sealed class AreaNewPage(SaveArea save) : Page
{
    private static readonly Choice[] Whose = [new("household", "form.household"), new("mine", "form.mine")];

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new AreaInput(null, form.Get("name"), form.Get("icon") is { Length: > 0 } i ? i : "home", form.Get("whose") != "mine"));
        return result.Ok ? PageResult.Redirect("/settings/areas", "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "area-form";
        var icons = new Choice[SaveArea.Icons.Length];
        for (var k = 0; k < icons.Length; k++) icons[k] = new Choice(SaveArea.Icons[k], "icon." + SaveArea.Icons[k], SaveArea.Icons[k]);
        page.Title("areas.new").AddDialog(new DialogCard("areas.new", "/settings/areas",
            [new Form("/settings/areas/new",
                new FormControl("name", "areas.name", Form, maxLength: 60).Required().Hints("off"),
                new FormSelect("icon", "areas.icon", Form, icons, "home"),
                new FormSegmented("whose", "form.whose", Form, Whose, "household")) { Id = id }],
            [], [new LinkButton("/settings/areas", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("areas.add", ButtonKind.Primary) { FormId = id, IconName = Ic.Plus }], 's'));
    }
}

/// <summary>Renames an area and changes its symbol, as a dialog over the list (decision 483); removing it is the button in the dialog's foot, which asks first.</summary>
[Page("/settings/areas/{id:guid}", "areas.write", MaxBody = 4096)]
public sealed class AreaEditPage(ListAreas areas, SaveArea save) : Page
{
    private AreaRow _area = default!;

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = a.Value.FirstOrDefault(x => x.Id == id);
        if (found is null) { c.Fail(Base.Core.Error.NotFound()); return; }
        _area = found;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new AreaInput(c.RouteGuid("id") ?? Guid.Empty, form.Get("name"), form.Get("icon") is { Length: > 0 } i ? i : "home", false));
        return result.Ok ? PageResult.Redirect("/settings/areas", "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var icons = new Choice[SaveArea.Icons.Length];
        for (var k = 0; k < icons.Length; k++) icons[k] = new Choice(SaveArea.Icons[k], "icon." + SaveArea.Icons[k], SaveArea.Icons[k]);
        var at = "/settings/areas/" + _area.Id.ToString("D");
        page.TitleOf(_area.Name).AddDialog(new DialogCard("areas.edit", "/settings/areas",
            [new Form(at,
                new FormControl("name", "areas.name", Form, maxLength: 60, start: _area.Name).Required().Hints("off"),
                new FormSelect("icon", "areas.icon", Form, icons, _area.Icon)) { Id = "area-edit-form" }],
            [new LinkButton(at + "/delete", "areas.remove_row", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }],
            [new LinkButton("/settings/areas", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("areas.save", ButtonKind.Primary) { FormId = "area-edit-form", IconName = Ic.Check }], 's'));
    }
}

/// <summary>Removing an area: the small question that names it (decision 485), then the post; its items stay, without an area.</summary>
[Page("/settings/areas/{id:guid}/delete", "areas.write", MaxBody = 4096)]
public sealed class AreaDeletePage(ListAreas areas, DeleteArea delete) : Page
{
    private AreaRow _area = default!;

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = a.Value.FirstOrDefault(x => x.Id == id);
        if (found is null) { c.Fail(Base.Core.Error.NotFound()); return; }
        _area = found;
    }

    public override void Define(PageBody page) =>
        page.TitleOf(_area.Name).AddDialog(new Confirm("areas.remove_title", "areas.remove_text", "n", _area.Items.ToString(System.Globalization.CultureInfo.InvariantCulture), "areas.remove_row", "/settings/areas/" + _area.Id.ToString("D") + "/delete", "/settings/areas")
        { IconName = Ic.Trash, TitleValues = [("name", _area.Name)] });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/settings/areas", "hint.removed_area") : PageResult.From(result.Error!);
    }
}
