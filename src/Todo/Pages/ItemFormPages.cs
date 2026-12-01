using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>A new item: the one short form (B2), as a dialog of its own address (DIALOG-01).</summary>
[Page("/items/new", "items.write")]
public sealed class ItemNewPage(ListAreas areas, SaveItem save) : Page
{
    private AreaRow[] _areas = [];

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, ItemForm.Read(form, null, 0));
        return result.Ok ? PageResult.Redirect("/items/" + result.Value.ToString("D"), "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) => page.Title("items.new").AddDialog(ItemForm.Dialog("items.new", "/items/new", "/", Form, _areas, null));
}

/// <summary>Changing an item: the same form with what it holds, and the version it was read at (a change on another device meanwhile is 409).</summary>
[Page("/items/{id:guid}/edit", "items.write")]
public sealed class ItemEditPage(ListAreas areas, ReadItem read, SaveItem save) : Page
{
    private AreaRow[] _areas = [];
    private ItemView _v = default!;

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var r = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _v = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(save, ItemForm.Read(form, id, int.TryParse(form.Get("version"), out var v) ? v : 0));
        return result.Ok ? PageResult.Redirect("/items/" + id.ToString("D"), "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var back = "/items/" + _v.Item.Id.ToString("D");
        page.TitleOf(_v.Item.Title).AddDialog(ItemForm.Dialog("items.edit", back + "/edit", back, Form, _areas, _v));
    }
}

/// <summary>The fields of an item, read and written once for both pages.</summary>
internal static class ItemForm
{
    private static readonly Choice[] Whose = [new("household", "form.household"), new("mine", "form.mine")];
    private static readonly Choice[] Comes = [new("after", "form.comes.after"), new("every", "form.comes.every"), new("weekdays", "form.comes.weekdays"), new("once", "form.comes.once")];
    private static readonly Choice[] Units = [new("day", "form.unit.day"), new("week", "form.unit.week"), new("month", "form.unit.month")];

    public static ItemInput Read(FormData form, Guid? id, int version)
    {
        var days = 0;
        for (var d = 0; d < 7; d++) if (form.Get("d" + (d + 1)) is "1" or "on" or "true") days |= 1 << d;
        static int? Int(string s) => int.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        return new ItemInput(id, version, form.Get("title"), form.Get("note"), form.Get("whose") != "mine", Guid.TryParse(form.Get("area"), out var a) ? a : null,
            form.Get("comes") is { Length: > 0 } k ? k : "after", Int(form.Get("n")), form.Get("unit"), days, Days.Parse(form.Get("starts")), Days.Parse(form.Get("due")), Int(form.Get("minutes")));
    }

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, AreaRow[] areas, ItemView? v)
    {
        const string id = "item-form";
        var i = v?.Item;
        var areaChoices = new Choice[areas.Length + 1];
        areaChoices[0] = new Choice("", "form.no_area");
        for (var k = 0; k < areas.Length; k++) areaChoices[k + 1] = new Choice(areas[k].Id.ToString("D"), "form.area_name", areas[k].Icon, areas[k].Name);
        var start = i?.StartsOn is { } s ? Days.Text(s) : "";
        var weekdays = new IComponent[7];
        for (var d = 0; d < 7; d++) weekdays[d] = new FormCheck("d" + (d + 1), Components.Bits.WeekdayKeys[d], state, i?.Rule is { Kind: "weekdays" } r && (r.Days & (1 << d)) != 0);
        var fields = new List<IComponent>
        {
            new FormControl("title", "form.title", state, maxLength: 200, start: i?.Title ?? "").Required().Hints("off"),
            new FormSegmented("whose", "form.whose", state, Whose, i is null || i.Household ? "household" : "mine"),
            new FormSelect("area", "form.area", state, areaChoices, v?.AreaId?.ToString("D") ?? ""),
            // the fields that only one kind needs are hidden by CSS from the chosen kind (app.css, :has; no script): without it every field shows and works
            new El(Tag.Div, new FormSegmented("comes", "form.comes", state, Comes, i is null ? "after" : i.Rule?.Kind ?? "once")).Class("comes-choice"),
            new El(Tag.Div,
                new FormControl("n", "form.n", state, ControlKind.Number, start: (i?.Rule?.N ?? 7).ToString(System.Globalization.CultureInfo.InvariantCulture)).Range("1", "365"),
                new El(Tag.Div, new FormSelect("unit", "form.unit", state, Units, i?.Rule?.Unit ?? "day")).Class("when-unit")).Class("form-row").Class("when-rule"),
            new El(Tag.Div, [new El(Tag.P, new T("form.weekdays")).Class("field-label"), new El(Tag.Div, weekdays).Class("weekday-checks")]).Class("field").Class("when-weekdays"),
            new El(Tag.Div, new FormControl("starts", "form.starts", state, ControlKind.Date, start: start).Hint("form.starts_hint")).Class("when-rule"),
            new El(Tag.Div, new FormControl("due", "form.due", state, ControlKind.Date, start: i?.DueOn is { } due ? Days.Text(due) : "").Hint("form.due_hint")).Class("when-once"),
            new El(Tag.Details,
                new El(Tag.Summary, new T("form.more")),
                new FormControl("minutes", "form.minutes", state, ControlKind.Number, start: i?.Minutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Range("1", "600"),
                new FormControl("note", "form.note", state, ControlKind.Multiline, maxLength: 2000, start: v?.Note ?? "")).Class("form-more").Class("stack"),
        };
        if (i is not null) fields.Add(new HiddenField("version", i.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new DialogCard(titleKey, closeHref, [new Form(action, [.. fields]) { Id = id, Layout = "stack item-form" }], [],
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet), new Button(i is null ? "form.add" : "common.save", ButtonKind.Primary) { FormId = id }]);
    }
}
