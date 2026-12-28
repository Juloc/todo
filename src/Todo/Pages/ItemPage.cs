using Base.Core;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// An item's own address (old links, reminders, other apps): it opens the task's window over the list it came from (<c>?from=</c>, else the one list). What the page once showed stands at the end of that window (<see cref="Components.TaskMore"/>).
/// </summary>
[Page("/items/{id:guid}", "items.read")]
public sealed class ItemPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect("/items/" + (c.RouteGuid("id") ?? Guid.Empty).ToString("D") + "/window?from=" + Uri.EscapeDataString(Back.Path(c.Query("from"), "/")));
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}

/// <summary>"Done earlier": one date (yesterday by default, at most a year back), posted like a tick with that day.</summary>
[Page("/items/{id:guid}/later", "items.write")]
public sealed class LaterPage(ReadItem read) : Page
{
    private ItemView _v = default!;
    private string _back = "/";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
        _back = "/items/" + _v.Item.Id.ToString("D") + "/window";
    }

    public override void Define(PageBody page)
    {
        const string id = "later-form";
        var yesterday = Days.Text(_v.Today.AddDays(-1));
        page.TitleOf(_v.Item.Title).AddDialog(new DialogCard("later.title", _back,
            [new Form("/items/" + _v.Item.Id.ToString("D") + "/done",
                new FormControl("on", "later.day", Form, ControlKind.Date, start: yesterday).Range(Days.Text(_v.Today.AddDays(-365)), Days.Text(_v.Today)).Required(),
                new HiddenField("cid", Guid.CreateVersion7().ToString("D")),
                new HiddenField("next", _back)) { Id = id }],
            [], [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("later.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 's'));
    }
}

/// <summary>
/// Deleting an item (decision 484): a post at once, no question; the item goes to the bin for 30 days and the toast says what, with Undo. The post names the version the page showed. No page of its own (a get answers 405).
/// </summary>
[Page("/items/{id:guid}/delete", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class ItemDeletePage(DeleteItem delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var version = int.TryParse(form.Get("version"), out var v) ? v : 0;
        var result = await c.Run(delete, new ItemVersion(id, version));
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(Back.Path(Back.Next(c, form), "/"), "hint.deleted", null, Back.UndoItems("id=" + id.ToString("D"), Back.Next(c, form)), new HintItem("item", id));
    }
}

/// <summary>Takes items out of the bin (the Undo of a delete): by <c>id</c>, or all that went in at one moment (<c>at</c>, a bulk delete). Within 30 days, for what the person could see and may delete. Leads back with "Taken back".</summary>
[Page("/items/restore", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class ItemsRestorePage(RestoreItems restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = Guid.TryParse(c.Query("id"), out var one) ? new[] { one } : null;
        DateTimeOffset? at = long.TryParse(c.Query("at"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        var result = await c.Run(restore, new RestoreInput(ids, at));
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(Back.Path(Back.Next(c, form), "/"), "hint.restored");
    }
}
