using Base.Ui;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>The areas: the household's (anyone may add or remove one) and the person's own; a short form adds one. Removing an area keeps its items, without an area.</summary>
[Page("/settings/areas", "items.read")]
public sealed class AreasPage(ListAreas areas, SaveArea save) : Page
{
    private AreaRow[] _areas = [];
    private bool _canWrite;

    private static readonly Choice[] Whose = [new("household", "form.household"), new("mine", "form.mine")];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("areas.write");
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new AreaInput(null, form.Get("name"), form.Get("icon") is { Length: > 0 } i ? i : "home", form.Get("whose") != "mine"));
        return result.Ok ? PageResult.Redirect("/settings/areas", "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("areas.title").Sub("areas.sub").Layout("narrow stack");
        page.Add(new Card(null, _areas.Length == 0 ? new EmptyState(Ic.Inbox, "areas.empty.title", "areas.empty.text") : new Rows(_areas, _canWrite)));
        if (!_canWrite) return;
        var icons = new Choice[SaveArea.Icons.Length];
        for (var k = 0; k < icons.Length; k++) icons[k] = new Choice(SaveArea.Icons[k], "icon." + SaveArea.Icons[k], SaveArea.Icons[k]);
        page.Add(new Card("areas.new", new Form("/settings/areas",
            new FormControl("name", "areas.name", Form, maxLength: 60).Required().Hints("off"),
            new FormSelect("icon", "areas.icon", Form, icons, "home"),
            new FormSegmented("whose", "form.whose", Form, Whose, "household"),
            new Button("areas.add", ButtonKind.Primary) { IconName = Ic.Plus })));
    }

    private sealed class Rows(AreaRow[] areas, bool canWrite) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("list lines area-list"u8);
            foreach (var a in areas)
            {
                h.Open(Tag.Li); h.Class("row"u8);
                h.Open(Tag.Span); h.Class("row-lead"u8); Icon.Write(ref h, a.Icon); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("row-main"u8);
                h.Open(Tag.Span); h.Class("row-title"u8); h.Text(a.Name); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("row-sub"u8); h.T(Components.Bits.Whose(a.Household)); h.Text(" · "); h.Plural("areas.items", a.Items); h.Close(Tag.Span);
                h.Close(Tag.Span);
                if (canWrite) PostButton.Write(ref h, "/settings/areas/", a.Id, "/delete", "areas.remove", ButtonKind.QuietDanger, Ic.Trash, true);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
    }
}

/// <summary>Removes an area (a post of the areas page); its items stay, without an area.</summary>
[Page("/settings/areas/{id:guid}/delete", "areas.write", PostOnly = true, MaxBody = 4096)]
public sealed class AreaDeletePage(DeleteArea delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/settings/areas", "hint.removed_area") : PageResult.From(result.Error!);
    }
}
