using Base.Service;
using Base.Ui;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// What a tick, "Done today" and "Done earlier" post: <c>cid</c> (the completion's id, made by the page), <c>on</c> (an earlier day, or nothing for today) and <c>next</c> (the page to
/// lead back to). It answers with a redirect to <c>next</c>, <c>undo=&lt;cid&gt;</c> and the row's place. No page of its own (a get answers 405); another person's private item is 404.
/// </summary>
[Page("/items/{id:guid}/done", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class CompletePage(Complete complete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var item = c.RouteGuid("id") ?? Guid.Empty;
        if (!Guid.TryParse(form.Get("cid"), out var cid) || cid == Guid.Empty) return PageResult.Fail(Base.Core.Error.Invalid("invalid", "The completion needs its id."));
        var on = Days.Parse(form.Get("on"));
        var result = await c.Run(complete, new CompleteInput(item, cid, on));
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(Undo.Back(form.Get("next"), "/", "undo", cid, item));
    }
}

/// <summary>Takes a completion back into the trash (the filled tick of a done row, the removal in an item's history, the undo of a tick); leads back with <c>back=&lt;id&gt;</c>.</summary>
[Page("/completions/{id:guid}/remove", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class RemovePage(RemoveCompletion remove) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(remove, id);
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(Undo.Back(form.Get("next"), "/", "back", id, result.Value));
    }
}

/// <summary>Puts a removed completion back (the undo of a removal), for the person who removed it, within ten minutes.</summary>
[Page("/completions/{id:guid}/restore", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class RestorePage(RestoreCompletion restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(restore, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) return PageResult.From(result.Error!);
        var to = RequestChecks.LocalOrNull(form.Get("next")) ?? "/";
        var hash = to.IndexOf('#');
        if (hash >= 0) to = to[..hash];
        return PageResult.Redirect(to + "#item-" + result.Value.ToString("D"), "hint.restored");
    }
}
