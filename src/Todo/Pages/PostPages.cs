using Base.Service;
using Base.Ui;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Where a post leads back to, and the base's hint action for its undo: a button in a small form with the session's token (one tap, the button is the confirmation; a GET never changes anything, SEC-04).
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

    /// <summary>The hint's "Undo": one tap, a button in a small form with the session's token that posts <paramref name="act"/> (<c>remove</c> or <c>restore</c>) and leads back to <paramref name="next"/> (the address carries it, <see cref="Next"/> reads it).</summary>
    public static HintAction Undo(string act, Guid completion, string? next) =>
        new("/completions/" + completion.ToString("D") + "/" + act + "?next=" + Uri.EscapeDataString(Path(next)), "common.undo", Post: true);

    /// <summary>The Undo of a delete into the bin (decision 484): a button in a small form that posts to <c>/items/restore</c> with what to take back (<paramref name="what"/>: <c>id=…</c> or <c>at=…</c>) and leads back to <paramref name="next"/>.</summary>
    public static HintAction UndoItems(string what, string? next) =>
        new("/items/restore?" + what + "&next=" + Uri.EscapeDataString(Path(next, "/items")), "common.undo", Post: true);

    /// <summary>The page to lead back to: the form's field, else the address (the undo button posts to an address with it).</summary>
    public static string? Next(PageContext c, FormData form) => form.Get("next") is { Length: > 0 } f ? f : c.Query("next");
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
        return PageResult.Redirect(Back.To(form.Get("next"), item), "hint.done", null, Back.Undo("remove", cid, form.Get("next")));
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
        return PageResult.Redirect(Back.To(Back.Next(c, form), result.Value.ItemId), "hint.removed", null, Back.Undo("restore", id, Back.Next(c, form)));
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
        return PageResult.Redirect(Back.To(Back.Next(c, form), result.Value), "hint.restored");
    }
}
