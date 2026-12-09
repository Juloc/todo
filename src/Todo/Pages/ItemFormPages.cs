using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>A new item: the one short form (B2), as a dialog of its own address (DIALOG-01). Its "Who" part (shared with, given to, rotation) is saved with the item.</summary>
[Page("/items/new", "items.write")]
public sealed class ItemNewPage(ListAreas areas, ListPeople people, SaveItem save, ReadAiChoice aiChoice) : Page
{
    private AreaRow[] _areas = [];
    private PersonRow[] _people = [];
    private Guid _me;

    public override async ValueTask Load(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var p = await c.Run(people, new Base.Service.None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, ItemForm.Read(form, null, 0));
        if (!result.Ok) return PageResult.From(result.Error!);
        var at = "/items/" + result.Value.ToString("D");
        // milestone 5: an item saved without an area or without a size gets both proposed, when the person's switch is on and the AI can be used (never an error: the page there says what it can)
        if (string.IsNullOrEmpty(form.Get("area")) || string.IsNullOrEmpty(form.Get("minutes")))
            if (await c.Run(aiChoice, new None()) is { Ok: true } ai && ai.Value is { Available: true, Suggest: true }) return PageResult.Redirect(at + "/fill-ai?auto=1", "hint.saved");
        return PageResult.Redirect(at, "hint.saved");
    }

    public override void Define(PageBody page) => page.Title("items.new").AddDialog(ItemForm.Dialog("items.new", "/items/new", "/", Form, _areas, null, _people, _me));
}

/// <summary>Changing an item: the same form with what it holds, and the version it was read at (a change on another device meanwhile is 409).</summary>
[Page("/items/{id:guid}/edit", "items.write")]
public sealed class ItemEditPage(ListAreas areas, ListPeople people, ReadItem read, SaveItem save) : Page
{
    private AreaRow[] _areas = [];
    private PersonRow[] _people = [];
    private ItemView _v = default!;
    private Guid _me;

    public override async ValueTask Load(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var p = await c.Run(people, new Base.Service.None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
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
        page.TitleOf(_v.Item.Title).AddDialog(ItemForm.Dialog("items.edit", back + "/edit", back, Form, _areas, _v, _people, _me));
    }
}

/// <summary>The fields of an item, read and written once for both pages.</summary>
internal static class ItemForm
{
    private static readonly Choice[] Whose = [new("household", "form.household"), new("mine", "form.mine")];
    private static readonly Choice[] Comes = [new("after", "form.comes.after"), new("every", "form.comes.every"), new("weekdays", "form.comes.weekdays"), new("once", "form.comes.once")];
    private static readonly Choice[] Holds = [new("none", "form.holds.none"), new("checklist", "form.holds.checklist"), new("project", "form.holds.project")];
    private static readonly Choice[] Priorities = [new("1", "form.priority.first"), new("2", "form.priority.normal"), new("3", "form.priority.last")];
    private static readonly Choice[] Units = [new("day", "form.unit.day"), new("week", "form.unit.week"), new("month", "form.unit.month")];

    /// <summary>
    /// The "Who" part: shared with (a private item; the owner decides), given to one person, and the rotation (a chore). The order of a rotation is the order of the list, by name; a tie goes to the
    /// first (docs/DECISIONS.md). Fields that make no sense for the chosen kind are hidden by CSS (no script).
    /// </summary>
    private static IEnumerable<IComponent> WhoPart(FormState state, ItemView? v, PersonRow[] people, Guid me, bool foreign)
    {
        var others = new List<CheckRow>(people.Length);
        var every = new List<CheckRow>(people.Length);
        var choices = new List<Choice> { new("", "form.assignee.nobody") };
        foreach (var p in people)
        {
            var id = p.Id.ToString("D");
            if (p.Id != me) others.Add(new CheckRow(id, null, v is not null && Array.Exists(v.Shared, x => x.Id == p.Id), p.Name));
            every.Add(new CheckRow(id, null, v is not null && Array.Exists(v.Rota, x => x.User == p.Id), p.Name));
            choices.Add(new Choice(id, "form.person_name", null, p.Name));
        }
        if (!foreign && others.Count > 0)
            yield return new El(Tag.Div, new CheckList("share", "form.share", state, [.. others]), new HiddenField("shared", "1")).Class("when-private");
        yield return new FormSelect("assignee", "form.assignee", state, [.. choices], v?.Item.AssigneeId?.ToString("D") ?? "");
        if (every.Count > 1)
            yield return new El(Tag.Div, new CheckList("rota", "form.rota", state, [.. every]), new El(Tag.P, new T("form.rota_hint")).Class("muted").Class("small")).Class("stack").Class("s").Class("when-rule");
    }

    public static ItemInput Read(FormData form, Guid? id, int version)
    {
        var days = 0;
        for (var d = 0; d < 7; d++) if (form.Get("d" + (d + 1)) is "1" or "on" or "true") days |= 1 << d;
        static int? Int(string s) => int.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        var comes = form.Get("comes") is { Length: > 0 } k ? k : "after";
        return new ItemInput(id, version, form.Get("title"), form.Get("note"), form.Get("whose") != "mine", Guid.TryParse(form.Get("area"), out var a) ? a : null,
            comes, Int(form.Get("n")), form.Get("unit"), days, Days.Parse(form.Get("starts")), Days.Parse(form.Get("due")), Int(form.Get("minutes")), ReadWho(form, comes),
            KeepWhose: id is not null && string.IsNullOrEmpty(form.Get("whose")),
            Holds: form.Get("holds") is { Length: > 0 } hold && hold != "none" ? hold : null,
            Priority: Int(form.Get("priority")) ?? 2, MinPart: Int(form.Get("min_part")), Splittable: form.Get("splittable") == "1", NotBefore: Days.Parse(form.Get("not_before")), NoReminder: form.Get("no_reminder") == "1",
            DueTime: TimeOnly.TryParseExact(form.Get("time"), ["HH:mm", "H:mm", "HH:mm:ss"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at : null);      // the dialog of a shared person has neither "whose" nor the area: they stay as they are
    }

    /// <summary>
    /// The "Who" part of a post: the sharing only when the form asked for it (<c>shared=1</c> is posted with the list, so an empty list means "nobody" and an absent one "leave it"), who it is given to, and
    /// the rotation in the order the form posted it (the order of its list, by name). The rotation field is hidden for a task, so what was ticked in it is dropped.
    /// </summary>
    private static ItemWho ReadWho(FormData form, string comes)
    {
        static Guid[] Ids(IReadOnlyList<string> values)
        {
            var ids = new List<Guid>(values.Count);
            foreach (var v in values) if (Guid.TryParse(v, out var g) && !ids.Contains(g)) ids.Add(g);
            return [.. ids];
        }
        return new ItemWho(form.Get("shared") == "1" ? Ids(form.GetAll("share")) : null, Guid.TryParse(form.Get("assignee"), out var who) ? who : null, comes == "once" ? [] : Ids(form.GetAll("rota")));
    }

    /// <summary>
    /// Is the item a private one of another person that is only shared with the writer? Then the form shows neither "whose", the area nor the sharing: only the owner decides those (owner, 2026-12-04).
    /// </summary>
    public static bool Foreign(ItemView? v) => v is not null && !v.Item.Household && !v.Mine;

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, AreaRow[] areas, ItemView? v, PersonRow[] people, Guid me)
    {
        const string id = "item-form";
        var i = v?.Item;
        var areaChoices = new Choice[areas.Length + 1];
        areaChoices[0] = new Choice("", "form.no_area");
        for (var k = 0; k < areas.Length; k++) areaChoices[k + 1] = new Choice(areas[k].Id.ToString("D"), "form.area_name", areas[k].Icon, areas[k].Name);
        var start = i?.StartsOn is { } s ? Days.Text(s) : "";
        var weekdays = new IComponent[7];
        for (var d = 0; d < 7; d++) weekdays[d] = new FormCheck("d" + (d + 1), Components.Bits.WeekdayKeys[d], state, i?.Rule is { Kind: "weekdays" } r && (r.Days & (1 << d)) != 0);
        var foreign = Foreign(v);
        var fields = new List<IComponent>
        {
            new FormControl("title", "form.title", state, maxLength: 200, start: i?.Title ?? "").Required().Hints("off"),
        };
        if (!foreign)
        {
            fields.Add(new FormSegmented("whose", "form.whose", state, Whose, i is null || i.Household ? "household" : "mine"));
            fields.Add(new FormSelect("area", "form.area", state, areaChoices, v?.AreaId?.ToString("D") ?? ""));
        }
        fields.AddRange(WhoPart(state, v, people, me, foreign));
        fields.AddRange(
        [
            // the fields that only one kind needs are hidden by CSS from the chosen kind (app.css, :has; no script): without it every field shows and works
            new El(Tag.Div, new FormSegmented("comes", "form.comes", state, Comes, i is null ? "after" : i.Rule?.Kind ?? "once")).Class("comes-choice"),
            new El(Tag.Div,
                new FormControl("n", "form.n", state, ControlKind.Number, start: (i?.Rule?.N ?? 7).ToString(System.Globalization.CultureInfo.InvariantCulture)).Range("1", "365"),
                new El(Tag.Div, new FormSelect("unit", "form.unit", state, Units, i?.Rule?.Unit ?? "day")).Class("when-unit")).Class("form-row").Class("when-rule"),
            new El(Tag.Div, [new El(Tag.P, new T("form.weekdays")).Class("field-label"), new El(Tag.Div, weekdays).Class("weekday-checks")]).Class("field").Class("when-weekdays"),
            new El(Tag.Div, new FormControl("starts", "form.starts", state, ControlKind.Date, start: start).Hint("form.starts_hint")).Class("when-rule"),
            new El(Tag.Div, new FormControl("due", "form.due", state, ControlKind.Date, start: i?.DueOn is { } due ? Days.Text(due) : "").Hint("form.due_hint")).Class("when-once"),
            new FormControl("time", "form.time", state, ControlKind.Time, start: i?.Time?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? ""),
            new El(Tag.Div, new FormSegmented("holds", "form.holds", state, Holds, i?.Holds ?? "none")).Class("holds-choice"),
            new El(Tag.Details,
                new El(Tag.Summary, new T("form.more")),
                new FormControl("minutes", "form.minutes", state, ControlKind.Number, start: i?.Minutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Range("1", "600"),
                new FormSelect("priority", "form.priority", state, Priorities, (v?.Planning?.Priority ?? 2).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new FormControl("min_part", "form.min_part", state, ControlKind.Number, start: v?.Planning?.MinPart?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Range("1", "600").Hint("form.min_part_hint"),
                new FormSwitch("splittable", "form.splittable", state, v?.Planning?.Splittable ?? false, "form.splittable_hint"),
                new FormControl("not_before", "form.not_before", state, ControlKind.Date, start: v?.Planning?.NotBefore is { } early ? Days.Text(early) : "").Hint("form.not_before_hint"),
                new FormSwitch("no_reminder", "form.no_reminder", state, v?.Planning?.NoReminder ?? false, "form.no_reminder_hint"),
                new FormControl("note", "form.note", state, ControlKind.Multiline, maxLength: 2000, start: v?.Note ?? "")).Class("form-more").Class("stack"),
        ]);
        if (i is not null) fields.Add(new HiddenField("version", i.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new DialogCard(titleKey, closeHref, [new Form(action, [.. fields]) { Id = id, Layout = "stack item-form" }], [],
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(i is null ? "form.add" : "common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]);
    }
}
