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

    /// <summary>The notice's "Undo" of a bulk act (done, day, area, person).</summary>
    public static HintAction Undo(DateTimeOffset at, bool done, string back) =>
        new("/items/bulk-undo?" + (done ? "done=" : "at=") + at.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + NextPart(back), "common.undo", Post: true);

    /// <summary>The address's part that carries the page to lead back to (<c>&amp;next=</c>, a local path, else All); the question's address, its form and its close link all carry it.</summary>
    public static string NextPart(string? next) => "&next=" + Uri.EscapeDataString(Back.Path(next, "/"));
}

/// <summary>
/// Where the bar of the list posts (the check boxes and the pill's buttons): <c>do=done</c> ticks the chosen items off at once; "move, area, person" need an answer first, so the post leads to the question as a dialog page
/// (<see cref="BulkPage"/>) with the ids in its address; <c>do=delete</c> moves them to the bin at once (decision 484) and the toast offers Undo. No page of its own (a get answers 405). Only items the person sees are touched; the services say so.
/// </summary>
[Page("/items/bulk", "items.write", PostOnly = true, MaxBody = 16384)]
public sealed class BulkEntryPage(CompleteItems complete, DeleteItems delete, MarkableItems markable) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = BulkIds.Read(form.GetAll("id").Append(c.Query("id")));      // the icon of a row posts its id in the address
        var back = Back.Path(Back.Next(c, form), "/");      // the page the acts were chosen on (the item's page, the list with its filters), else All
        if (form.Get("marked") == "1" && ids.Length > 0)
        {
            var mine = await c.Run(markable, ids);
            if (!mine.Ok) return PageResult.From(mine.Error!);
            ids = mine.Value;
        }
        if (ids.Length == 0) return PageResult.Redirect(back, "hint.bulk_none");
        var act = form.Get("do");
        if (act == "done")
        {
            var result = await c.Run(complete, new BulkInput(ids));
            if (!result.Ok) return PageResult.From(result.Error!);
            var ticked = result.Value.Changed;
            if (ticked == 0) return PageResult.Redirect(back);
            return PageResult.Redirect(back, ticked == 1 ? "hint.done" : "hint.done_n", [("n", ticked)], BulkIds.Undo(result.Value.At!.Value, true, back));
        }
        if (act == "delete")
        {
            // into the bin at once, no question (decision 484): the toast says how many, with Undo for all of them
            var deleted = await c.Run(delete, new BulkInput(ids));
            if (!deleted.Ok) return PageResult.From(deleted.Error!);
            var to = back;
            var gone = deleted.Value.Changed;
            var skipped = deleted.Value.Skipped;
            // what was left alone is said: rows the person may not remove (another person's private item shared with them) are no silent no-op
            if (gone == 0) return skipped == 0 ? PageResult.Redirect(to) : PageResult.Redirect(to, skipped == 1 ? "hint.skipped_one" : "hint.skipped", [("n", skipped)]);
            var undo = Back.UndoItems("at=" + deleted.Value.At!.Value.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), to);
            if (skipped > 0) return PageResult.Redirect(to, "hint.deleted_skipped", [("n", gone), ("skipped", skipped)], undo);
            return PageResult.Redirect(to, gone == 1 ? "hint.deleted" : "hint.deleted_n", [("n", gone)], undo, gone == 1 && ids.Length == 1 ? new HintItem("item", ids[0]) : null);
        }
        if (act is not ("move" or "area" or "person")) return PageResult.Redirect(back);
        return PageResult.Redirect("/items/bulk/" + act + "?" + string.Join('&', ids.Select(i => "id=" + i.ToString("D"))) + BulkIds.NextPart(back));
    }
}

/// <summary>
/// The question of a bulk act that needs one (move to a day, put into an area, give to a person): a small dialog over the list. It stands at its own address, so a single item's menu opens it too (<c>?id=</c> with one id).
/// The post names the ids again, in its hidden fields and in the form's address, so an answer that shows the dialog again (a field error) loads the same ids. Another person's private item is never touched (every service names the visibility, DATA-03).
/// </summary>
[Page("/items/bulk/{act}", "items.write")]
public sealed class BulkPage(ListAreas areas, ListPeople people, MoveItems move, ClearDayOfItems noDay, SetAreaOfItems area, AssignItems assign, Zones zones, TimeProvider time) : Page
{
    private string _act = "";
    private Guid[] _ids = [];
    private string _next = "/";      // ?next=: where the person was, the close link, Cancel and every success lead back to it
    private AreaRow[] _areas = [];
    private PersonRow[] _people = [];

    public override async ValueTask Load(PageContext c)
    {
        _act = c.Route("act") ?? "";
        if (_act is not ("move" or "area" or "person")) { c.Fail(Error.NotFound()); return; }
        _ids = BulkIds.Read([c.Query("id")]);
        _next = Back.Path(c.Query("next"), "/");
        if (_act == "area") { var a = await c.Run(areas, new Base.Service.None()); if (!a.Ok) { c.Fail(a.Error!); return; } _areas = a.Value; }
        if (_act == "person") { var p = await c.Run(people, new Base.Service.None()); if (!p.Ok) { c.Fail(p.Error!); return; } _people = p.Value; }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var act = c.Route("act") ?? "";
        var ids = BulkIds.Read(form.GetAll("id"));
        var back = Back.Path(Back.Next(c, form), "/");
        switch (act)
        {
            case "move":
                // a press on a day of the calendar, or one of its two keys: "Heute" and "Ohne Tag"
                if (form.Get("to") == "none")
                {
                    var cleared = await c.Run(noDay, new BulkInput(ids));
                    return Done(cleared, back, "hint.moved");
                }
                var chosen = form.Get("to") == "today" ? Days.Today(zones, c.Caller!, time) : Days.Parse(form.Get("day"));
                if (chosen is not { } day) return PageResult.Again(new Error(ErrorKind.Invalid, "invalid", "Choose a day.", new Dictionary<string, string> { ["day"] = Validator.Required }));
                var moved = await c.Run(move, new BulkInput(ids, null, day));
                return Done(moved, back, "hint.moved");
            case "area": return Done(await c.Run(area, new BulkInput(ids, Guid.TryParse(form.Get("area"), out var a) ? a : null)), back);
            case "person": return Done(await c.Run(assign, new BulkInput(ids, Guid.TryParse(form.Get("person"), out var p) ? p : null)), back);
            default: return PageResult.From(Error.NotFound());
        }
    }

    private static PageResult Done(Result<BulkResult> result, string back, string hint = "hint.saved")
    {
        if (!result.Ok) return PageResult.From(result.Error!);
        var (changed, _, at) = result.Value;
        return PageResult.Redirect(back, hint, [("n", changed)], changed > 0 ? BulkIds.Undo(at!.Value, false, back) : null);
    }

    public override void Define(PageBody page)
    {
        const string id = "bulk-form";
        var fields = new List<IComponent>();
        foreach (var i in _ids) fields.Add(new HiddenField("id", i.ToString("D")));
        fields.Add(new HiddenField("next", _next));
        var count = _ids.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string save = "common.save";
        ButtonKind kind = ButtonKind.Primary;
        string icon = Ic.Check;
        switch (_act)
        {
            case "move":
                fields.Add(new CalendarPick("day", null, "bulk.day"));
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
        List<IComponent> start = [], end = [];
        if (_act == "move")
        {
            start.Add(new Button("win.no_day", ButtonKind.Quiet) { FormId = id, Name = "to", Value = "none" });
            end.Add(new Button("win.today", ButtonKind.Primary) { FormId = id, Name = "to", Value = "today", IconName = "sun" });
        }
        else
        {
            start.Add(new LinkButton(_next, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X });
            end.Add(new Button(save, kind) { FormId = id, IconName = icon });
        }
        page.Title(title).AddDialog(new DialogCard(title, _next,
            [_ids.Length == 1 ? new Text("") : new El(Tag.P, new Say("bulk.count", ("n", count))).Class("muted"), new Form("/items/bulk/" + _act + "?" + string.Join('&', _ids.Select(i => "id=" + i.ToString("D"))) + BulkIds.NextPart(_next), [.. fields]) { Id = id, Layout = "stack" }],
            [.. start], [.. end], 's'));
    }
}

/// <summary>The "Undo" of a bulk act's notice: <c>?at=</c> (day, area, person) or <c>?done=</c>, the act's moment in milliseconds.</summary>
[Page("/items/bulk-undo", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class BulkUndoPage(UndoBulk undo) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = c.Query("done") is not null;
        if (!long.TryParse(c.Query("done") ?? c.Query("at"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) || ms > 253402300799999) return PageResult.Fail(Error.Invalid("invalid", "The moment of the act is missing."));
        var result = await c.Run(undo, new BulkUndoInput(DateTimeOffset.FromUnixTimeMilliseconds(ms), done));
        return result.Ok ? PageResult.Redirect(Back.Path(Back.Next(c, form), "/"), "hint.restored") : PageResult.From(result.Error!);
    }
}
