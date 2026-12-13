using Base.Core;
using Base.Ui;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// The labels (docs/PLAN-daily-use.md, slice D): the household's (anyone with areas.write may add, change or remove one) and the person's own; a short form adds one, the name opens the page that renames and recolours it.
/// Removing a label keeps its items, without it. Another person's private label never shows here (<c>Visible.Label</c>).
/// </summary>
[Page("/settings/labels", "items.read")]
public sealed class LabelsPage(ListLabels labels, SaveLabel save) : Page
{
    private LabelRow[] _labels = [];
    private bool _canWrite;
    private string? _sortKey, _sortDir;

    private static readonly Choice[] Whose = [new("household", "form.household"), new("mine", "form.mine")];

    /// <summary>The ten colours, in the order of the base's <c>--cat-0</c> to <c>--cat-9</c>.</summary>
    internal static readonly Choice[] Colours = [.. Enumerable.Range(0, SaveLabel.Colours).Select(k => new Choice(k.ToString(System.Globalization.CultureInfo.InvariantCulture), "colour." + k))];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("areas.write");
        _sortKey = c.Query("sort"); _sortDir = c.Query("dir");
        var a = await c.Run(labels, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _labels = a.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var colour = int.TryParse(form.Get("colour"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        var result = await c.Run(save, new LabelInput(null, form.Get("name"), colour, form.Get("whose") != "mine"));
        return result.Ok ? PageResult.Redirect("/settings/labels", "hint.saved") : PageResult.From(result.Error!);
    }

    private static readonly string[] Sorts = ["name", "whose", "items"];

    /// <summary>A coloured dot and the name (a link to the dialog that changes the label, for a person who may).</summary>
    private static void Name(ref Html h, LabelRow l, bool link)
    {
        h.Open(Tag.Span); h.Class("cell-icon"u8);
        h.Open(Tag.Span); h.Class("cat-dot"u8); h.Class("cat-" + l.Colour.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span);
        if (link) { h.Open(Tag.A); h.SetUrl(Attr.Href, "/settings/labels/", l.Id); h.Use("c/DialogHost.js"); h.Flag(Attr.DataDialog); h.Text(l.Name); h.Close(Tag.A); }
        else h.Text(l.Name);
        h.Close(Tag.Span);
    }

    public override void Define(PageBody page)
    {
        page.Title("labels.title").Sub("labels.sub").Layout("narrow stack");
        var sort = TableSort.Parse(_sortKey, _sortDir, Sorts, "name", false);
        var rows = (LabelRow[])_labels.Clone();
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
        var link = _canWrite;
        Column<LabelRow>[] columns =
        [
            new("labels.col.name", (ref Html h, LabelRow l) => Name(ref h, l, link)) { SortKey = "name" },
            new("labels.col.whose", static (ref Html h, LabelRow l) => h.T(Components.Bits.Whose(l.Household))) { SortKey = "whose" },
            new("labels.col.items", static (ref Html h, LabelRow l) => h.Plural("areas.items", l.Items)) { SortKey = "items", End = true },
        ];
        page.Add(new Table<LabelRow>(rows, columns, "labels.empty.title")
        {
            LabelKey = "labels.title",
            Explorer = true,
            Key = "labels",
            Empty = new EmptyState(Ic.Inbox, "labels.empty.title", "labels.empty.text"),
            Sort = new TableSort(sort.Key, sort.Descending, "/settings/labels"),
            Foot = new Say("table.shown", ("n", rows.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        });
        if (!_canWrite) return;
        page.Add(new Card("labels.new", new Form("/settings/labels",
            new FormControl("name", "labels.name", Form, maxLength: SaveLabel.NameMax).Required().Hints("off"),
            new FormSelect("colour", "labels.colour", Form, Colours, "0"),
            new FormSegmented("whose", "form.whose", Form, Whose, "household")) { Id = "label-form" }));
        page.Add(new ActionBar(null, null, new Button("labels.add", ButtonKind.Primary) { FormId = "label-form", IconName = Ic.Plus }) { Pill = true, InHeadWide = true });
    }
}

/// <summary>Renames and recolours a label as a dialog over the list (decision 483; a household label by anyone with areas.write, a private one only by its owner: another person's is not found). Removing it is the button in the foot, which asks first.</summary>
[Page("/settings/labels/{id:guid}", "areas.write", MaxBody = 4096)]
public sealed class LabelEditPage(ListLabels labels, SaveLabel save) : Page
{
    private LabelRow _label = default!;

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(labels, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = a.Value.FirstOrDefault(l => l.Id == id);
        if (found is null) { c.Fail(Error.NotFound()); return; }
        _label = found;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var colour = int.TryParse(form.Get("colour"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        var result = await c.Run(save, new LabelInput(c.RouteGuid("id") ?? Guid.Empty, form.Get("name"), colour, false));
        return result.Ok ? PageResult.Redirect("/settings/labels", "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var at = "/settings/labels/" + _label.Id.ToString("D");
        // no undo for a label (its links to the items would be lost): removing asks first and names the label
        page.TitleOf(_label.Name).AddDialog(new DialogCard("labels.edit", "/settings/labels",
            [new Form(at,
                new FormControl("name", "labels.name", Form, maxLength: SaveLabel.NameMax, start: _label.Name).Required().Hints("off"),
                new FormSelect("colour", "labels.colour", Form, LabelsPage.Colours, _label.Colour.ToString(System.Globalization.CultureInfo.InvariantCulture))) { Id = "label-edit-form" }],
            [new LinkButton(at + "/delete", "labels.remove_row", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }],
            [new LinkButton("/settings/labels", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("labels.save", ButtonKind.Primary) { FormId = "label-edit-form", IconName = Ic.Check }], 's'));
    }
}

/// <summary>Removing a label: the small question that names it (decision 485), then the post; its items stay, without it.</summary>
[Page("/settings/labels/{id:guid}/delete", "areas.write", MaxBody = 4096)]
public sealed class LabelDeletePage(ListLabels labels, DeleteLabel delete) : Page
{
    private LabelRow _label = default!;

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(labels, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = a.Value.FirstOrDefault(l => l.Id == id);
        if (found is null) { c.Fail(Error.NotFound()); return; }
        _label = found;
    }

    public override void Define(PageBody page) =>
        page.TitleOf(_label.Name).AddDialog(new Confirm("labels.remove_title", "labels.remove_text", "n", _label.Items.ToString(System.Globalization.CultureInfo.InvariantCulture), "labels.remove_row", "/settings/labels/" + _label.Id.ToString("D") + "/delete", "/settings/labels")
        { IconName = Ic.Trash, TitleValues = [("name", _label.Name)] });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/settings/labels", "hint.removed_label") : PageResult.From(result.Error!);
    }
}
