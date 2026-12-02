using Base.Service;
using Base.Ui;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Where a post leads back to, and the base's hint link for its undo. A hint link is a plain GET link of this server (a GET never changes anything, SEC-04), so "Undo" leads to a small
/// page that asks and posts (<see cref="TakeBackPage"/>, <see cref="PutBackPage"/>).
/// </summary>
internal static class Back
{
    /// <summary><paramref name="next"/> (a local path, else the fallback) without its fragment.</summary>
    public static string Path(string? next, string fallback = "/")
    {
        var to = RequestChecks.LocalOrNull(next) ?? fallback;
        var hash = to.IndexOf('#');
        return hash >= 0 ? to[..hash] : to;
    }

    /// <summary>The address to lead back to with the row's place (<c>#item-&lt;id&gt;</c>), so the browser keeps the place without script.</summary>
    public static string To(string? next, Guid item) => Path(next) + "#item-" + item.ToString("D");

    /// <summary>The hint's link "Undo": the page that asks first, then leads back to <paramref name="next"/>.</summary>
    public static HintAction Undo(string page, Guid completion, string? next) =>
        new("/completions/" + completion.ToString("D") + "/" + page + "?next=" + Uri.EscapeDataString(Path(next)), "common.undo");
}

/// <summary>
/// What a tick, "Done today" and "Done earlier" post: <c>cid</c> (the completion's id, made by the page), <c>on</c> (an earlier day, or nothing for today) and <c>next</c> (the page to
/// lead back to). It answers with a redirect to <c>next</c> and the row's place, with the hint "Done" and its link "Undo". No page of its own (a get answers 405); another person's
/// private item is 404.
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
        return PageResult.Redirect(Back.To(form.Get("next"), item), "hint.done", null, Back.Undo("take-back", cid, form.Get("next")));
    }
}

/// <summary>Takes a completion back into the trash (the filled tick of a done row, the removal in an item's history, the undo of a tick); leads back with the hint "Taken back" and its "Undo".</summary>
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
        return PageResult.Redirect(Back.To(form.Get("next"), result.Value), "hint.removed", null, Back.Undo("put-back", id, form.Get("next")));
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
        return PageResult.Redirect(Back.To(form.Get("next"), result.Value), "hint.restored");
    }
}

/// <summary>The link "Undo" of the hint after a tick: asks once more and posts the removal. The question carries nothing of the completion (the post finds it, or answers 404).</summary>
[Page("/completions/{id:guid}/take-back", "items.write")]
public sealed class TakeBackPage : Page
{
    private string _next = "/";
    private Guid _id;

    public override ValueTask Load(PageContext c)
    {
        _next = Back.Path(c.Query("next"));
        _id = c.RouteGuid("id") ?? Guid.Empty;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) =>
        page.Title("undo.take_title").AddDialog(new Confirm("undo.take_title", "undo.take_text", null, null, "common.undo", "/completions/" + _id.ToString("D") + "/remove", _next, danger: false)
        {
            IconName = Ic.Refresh,
            Fields = [("next", _next)],
        });
}

/// <summary>The link "Undo" of the hint after a removal: asks once more and posts the restore.</summary>
[Page("/completions/{id:guid}/put-back", "items.write")]
public sealed class PutBackPage : Page
{
    private string _next = "/";
    private Guid _id;

    public override ValueTask Load(PageContext c)
    {
        _next = Back.Path(c.Query("next"));
        _id = c.RouteGuid("id") ?? Guid.Empty;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) =>
        page.Title("undo.put_title").AddDialog(new Confirm("undo.put_title", "undo.put_text", null, null, "common.undo", "/completions/" + _id.ToString("D") + "/restore", _next, danger: false)
        {
            IconName = Ic.Refresh,
            Fields = [("next", _next)],
        });
}
