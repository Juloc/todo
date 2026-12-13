using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>The ids of the items an act names: the check boxes of the list post <c>id</c> once for each, the question's address carries them as <c>?id=a&amp;id=b</c> (read back as "a,b"). Anything that is no id is dropped; at most <see cref="BulkInput.Max"/>.</summary>
internal static class BulkIds
{
    public static Guid[] Read(IEnumerable<string?> values)
    {
        var ids = new List<Guid>();
        foreach (var value in values)
            foreach (var part in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Guid.TryParse(part, out var id) && !ids.Contains(id) && ids.Count < BulkInput.Max) ids.Add(id);
        return [.. ids];
    }
}

/// <summary>
/// Where the bar of the list posts (the check boxes and the pill's buttons): <c>do=done</c> ticks the chosen items off at once; "move, area, person" need an answer first, so the post leads to the question as a dialog page
/// (<see cref="BulkPage"/>) with the ids in its address; <c>do=delete</c> moves them to the bin at once (decision 484) and the toast offers Undo. No page of its own (a get answers 405). Only items the person sees are touched; the services say so.
/// </summary>
[Page("/items/bulk", "items.write", PostOnly = true, MaxBody = 16384)]
public sealed class BulkEntryPage(BulkComplete complete, BulkDelete delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = BulkIds.Read(form.GetAll("id"));
        if (ids.Length == 0) return PageResult.Redirect("/items", "hint.bulk_none");
        var act = form.Get("do");
        if (act == "done")
        {
            var result = await c.Run(complete, new BulkInput(ids));
            return result.Ok ? PageResult.Redirect("/items", "hint.done") : PageResult.From(result.Error!);
        }
        if (act == "delete")
        {
            // into the bin at once, no question (decision 484): the toast says how many, with Undo for all of them
            var deleted = await c.Run(delete, new BulkInput(ids));
            if (!deleted.Ok) return PageResult.From(deleted.Error!);
            var to = Back.Path(form.Get("next"), "/items");
            var gone = deleted.Value.Changed;
            var skipped = deleted.Value.Skipped;
            // what was left alone is said: rows the person may not remove (another person's private item shared with them) are no silent no-op
            if (gone == 0) return skipped == 0 ? PageResult.Redirect(to) : PageResult.Redirect(to, skipped == 1 ? "hint.skipped_one" : "hint.skipped", [("n", skipped)]);
            var undo = Back.UndoItems("at=" + deleted.Value.At!.Value.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), to);
            if (skipped > 0) return PageResult.Redirect(to, "hint.deleted_skipped", [("n", gone), ("skipped", skipped)], undo);
            return PageResult.Redirect(to, gone == 1 ? "hint.deleted" : "hint.deleted_n", [("n", gone)], undo, gone == 1 && ids.Length == 1 ? new HintItem("item", ids[0]) : null);
        }
        if (act is not ("move" or "area" or "person")) return PageResult.Redirect("/items");
        return PageResult.Redirect("/items/bulk/" + act + "?" + string.Join('&', ids.Select(i => "id=" + i.ToString("D"))));
    }
}

/// <summary>
/// The question of a bulk act that needs one (move to a day, put into an area, give to a person): a small dialog over the list. It stands at its own address, so a single item's menu opens it too (<c>?id=</c> with one id).
/// The post names the ids again, in its hidden fields and in the form's address, so an answer that shows the dialog again (a field error) loads the same ids. Another person's private item is never touched (every service names the visibility, DATA-03).
/// </summary>
[Page("/items/bulk/{act}", "items.write")]
public sealed class BulkPage(ListAreas areas, ListPeople people, BulkMove move, BulkArea area, BulkAssign assign, Zones zones, TimeProvider time) : Page
{
    private static readonly Choice[] DayChoices = [new("today", "form.day.today"), new("tomorrow", "form.day.tomorrow"), new("weekend", "form.day.weekend"), new("nextweek", "form.day.nextweek"), new("date", "form.day.pick")];

    private string _act = "";
    private Guid[] _ids = [];
    private AreaRow[] _areas = [];
    private PersonRow[] _people = [];

    public override async ValueTask Load(PageContext c)
    {
        _act = c.Route("act") ?? "";
        if (_act is not ("move" or "area" or "person")) { c.Fail(Error.NotFound()); return; }
        _ids = BulkIds.Read([c.Query("id")]);
        if (_act == "area") { var a = await c.Run(areas, new Base.Service.None()); if (!a.Ok) { c.Fail(a.Error!); return; } _areas = a.Value; }
        if (_act == "person") { var p = await c.Run(people, new Base.Service.None()); if (!p.Ok) { c.Fail(p.Error!); return; } _people = p.Value; }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var act = c.Route("act") ?? "";
        var ids = BulkIds.Read(form.GetAll("id"));
        switch (act)
        {
            case "move":
                // the same day buttons as the item form; a button wins over the date field, "Datum" leaves it to the field
                var chosen = DayChoice.Resolve(form.Get("dayq"), Days.Today(zones, c.Caller!, time)) ?? Days.Parse(form.Get("day"));
                if (chosen is not { } day) return PageResult.Again(new Error(ErrorKind.Invalid, "invalid", "Choose a day.", new Dictionary<string, string> { ["day"] = Validator.Required }));
                var moved = await c.Run(move, new BulkInput(ids, null, day));
                return moved.Ok ? PageResult.Redirect("/items", "hint.moved", [("n", moved.Value.Changed)]) : PageResult.From(moved.Error!);
            case "area": return Done(await c.Run(area, new BulkInput(ids, Guid.TryParse(form.Get("area"), out var a) ? a : null)));
            case "person": return Done(await c.Run(assign, new BulkInput(ids, Guid.TryParse(form.Get("person"), out var p) ? p : null)));
            default: return PageResult.From(Error.NotFound());
        }
    }

    private static PageResult Done<T>(Result<T> result, string hint = "hint.saved") => result.Ok ? PageResult.Redirect("/items", hint) : PageResult.From(result.Error!);

    public override void Define(PageBody page)
    {
        const string id = "bulk-form";
        var fields = new List<IComponent>();
        foreach (var i in _ids) fields.Add(new HiddenField("id", i.ToString("D")));
        var count = _ids.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string save = "common.save";
        ButtonKind kind = ButtonKind.Primary;
        string icon = Ic.Check;
        switch (_act)
        {
            case "move":
                fields.Insert(0, new El(Tag.Div,
                    new FormSegmented("dayq", "form.day", Form, DayChoices, "today"),
                    new El(Tag.Div, new FormControl("day", "form.day.pick", Form, ControlKind.Date, start: "")).Class("day-date")).Class("stack").Class("day-choice").Class("bulk-day"));
                break;
            case "area":
                var areaChoices = new List<Choice> { new("", "form.no_area") };
                foreach (var a in _areas) areaChoices.Add(new Choice(a.Id.ToString("D"), "form.area_name", a.Icon, a.Name));
                fields.Insert(0, new FormSelect("area", "form.area", Form, [.. areaChoices], ""));
                break;
            case "person":
                var personChoices = new List<Choice> { new("", "form.assignee.nobody") };
                foreach (var p in _people) personChoices.Add(new Choice(p.Id.ToString("D"), "form.person_name", null, p.Name));
                fields.Insert(0, new FormSelect("person", "form.assignee", Form, [.. personChoices], ""));
                break;
            default: break;
        }
        var title = "bulk." + _act + "_title";
        page.Title(title).AddDialog(new DialogCard(title, "/items",
            [new El(Tag.P, new Say("bulk.count", ("n", count))).Class("muted"), new Form("/items/bulk/" + _act + "?" + string.Join('&', _ids.Select(i => "id=" + i.ToString("D"))), [.. fields]) { Id = id, Layout = "stack" }],
            [], [new LinkButton("/items", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(save, kind) { FormId = id, IconName = icon }], 's'));
    }
}
