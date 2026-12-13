using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// The lines of a checklist on an item's page (docs/ARCHITECTURE.md, section 7): a row per line with its tick (a line's tick is its state) and a removal. The steps of a project are <c>StepsTable</c>'s (a step's tick is a completion of its own). Every button is a post, so it works without script.
/// </summary>
internal sealed class Lines(ItemView v, bool canWrite, string here) : IComponent
{
    public void Write(ref Html h)
    {
        var action = "/items/" + v.Item.Id.ToString("D") + "/lines";
        if (v.Lines.Length == 0)
        {
            h.Open(Tag.P); h.Class("muted small"u8); h.T("lines.empty.checklist"); h.Close(Tag.P);
            return;
        }
        h.Open(Tag.Ul); h.Class("list lines line-list"u8);
        for (var k = 0; k < v.Lines.Length; k++)
        {
            var line = v.Lines[k];
            var done = line.State == "done";
            h.Open(Tag.Li); h.Class("row"u8); if (done) h.Class("done"u8);
            Bits.RowId(ref h, line.Id);
            (string Name, string Value)[] title = [("title", line.Title)];
            if (!canWrite)
            {
                h.Open(Tag.Span); h.Class("g"u8); h.Open(Tag.Span); h.Class("rn"u8); h.Text(line.Title); h.Close(Tag.Span); h.Close(Tag.Span);
                h.Close(Tag.Li);
                continue;
            }
            if (done) TickButton.Write(ref h, "", true, "row.untick", action, title, [("do", "untick"), ("line", line.Id.ToString("D")), ("next", here)], Swaps.ItemLines, swapFocus: line.Id.ToString("D"));
            else TickButton.Write(ref h, action, false, "row.tick", null, title, [("do", "tick"), ("line", line.Id.ToString("D")), ("next", here)], Swaps.ItemLines, swapFocus: line.Id.ToString("D"));
            h.Open(Tag.Span); h.Class("g"u8); h.Open(Tag.Span); h.Class("rn line-title"u8); h.Text(line.Title); h.Close(Tag.Span); h.Close(Tag.Span);
            PostButton.Write(ref h, action, "lines.remove", ButtonKind.Quiet, Ic.Trash, true, ("do", "delete"), ("line", line.Id.ToString("D")), ("next", here));
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

/// <summary>
/// What the buttons of an item's lines post, all to this one address (like the Google page): <c>do</c> is add (with <c>title</c>), tick or untick (a line of a checklist), delete, up or down (a step of
/// a project), and <c>line</c> names the line. The services find a line through its PARENT's visibility, so a guessed line of another person's private item is 404 whatever the address says. It leads back
/// to the item's page at the line. No page of its own (a get answers 405).
/// </summary>
[Page("/items/{id:guid}/lines", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class ItemLinesPage(AddLine add, TickLine tick, DeleteLine delete, MoveStep move) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var parent = c.RouteGuid("id") ?? Guid.Empty;
        var next = "/items/" + parent.ToString("D");
        if (form.Get("next") is { Length: > 0 } n) next = n;
        Guid.TryParse(form.Get("line"), out var line);
        switch (form.Get("do"))
        {
            case "add":
            {
                var made = await c.Run(add, new LineInput(parent, form.Get("title")));
                if (made.Ok) return PageResult.Redirect(Back.To(next, made.Value));
                return made.Error!.Fields is { Count: > 0 } ? PageResult.Redirect(Back.Path(next), "hint.line_empty") : PageResult.From(made.Error!);
            }
            case "tick" or "untick":
            {
                var result = await c.Run(tick, new TickLineInput(line, form.Get("do") == "tick"));
                return result.Ok ? PageResult.Redirect(Back.To(next, line)) : PageResult.From(result.Error!);
            }
            case "delete":
            {
                var result = await c.Run(delete, line);
                if (!result.Ok) return PageResult.From(result.Error!);
                // a step goes to the bin: the same toast as an item, with Undo; a line of a checklist is only removed
                return result.Value
                    ? PageResult.Redirect(Back.Path(next), "hint.deleted", null, Back.UndoItems("id=" + line.ToString("D"), next), new HintItem("item", line))
                    : PageResult.Redirect(Back.Path(next), "hint.line_removed");
            }
            case "up" or "down":
            {
                var result = await c.Run(move, new MoveStepInput(line, form.Get("do") == "up" ? -1 : 1));
                return result.Ok ? PageResult.Redirect(Back.To(next, line)) : PageResult.From(result.Error!);
            }
            default:
                return PageResult.From(Error.Invalid("invalid", "Unknown step."));
        }
    }
}

/// <summary>
/// The one field of quick capture (docs/DECISIONS.md, 2026-12-04) on Today and All: a line with <c>#area</c>, <c>@person</c>, a day word, a time and a repeat; the rest is the title. The field and its button stand on one line; the syntax is in a tooltip, not under the field (UI rulebook D7). Posts to <c>/capture</c> and leads back.
/// </summary>
internal sealed class CaptureBar(FormState state, string next) : IComponent
{
    // a wide screen: the add row at the top of the list (v3 ".addrow": a plus, the hint text, "Enter" at the right); a phone has the AddBar above the pill instead (app.css hides this one there)
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("add-row"u8);
        Icon.Write(ref h, Ic.Plus);
        new Form("/capture",
            new FormControl("text", "capture.label", state, maxLength: 400).LabelHidden("capture.placeholder").Hints("off"),
            new HiddenField("next", next),
            new Button("capture.add", ButtonKind.Primary)) { Id = "capture-form", Layout = "line" }.Write(ref h);
        h.Open(Tag.Span); h.Class("hint"u8); h.T("capture.enter"); h.Close(Tag.Span);
        new InfoTip("capture-tip", "capture.hint").Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>Makes an item from one captured line and leads back to <c>next</c> (a local path) with a hint; an empty line asks for words.</summary>
[Page("/capture", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class CapturePage(CaptureItem capture) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(capture, new CaptureInput(form.Get("text")));
        if (result.Ok)
        {
            var to = Back.Path(form.Get("next"));
            return PageResult.Redirect(to + (to.Contains('?') ? "&" : "?") + "added=" + result.Value.ToString("D"));
        }
        return result.Error!.Fields is { Count: > 0 } ? PageResult.Redirect(Back.Path(form.Get("next")), "hint.capture_empty") : PageResult.From(result.Error!);
    }
}

/// <summary>
/// The line after a capture (in place, on Today): what was added and when it is due, with a link to the item. A hint cookie carries whole numbers only (nothing personal travels in it), so the title cannot go in it; the
/// capture leads back with <c>?added=&lt;id&gt;</c> and the page reads the item like any other read (same permission, another person's private item shows nothing). The words come from <see cref="CaptureHint"/>.
/// </summary>
internal sealed class CapturedLine(ItemRow row, DateOnly today) : IComponent
{
    /// <summary>What a page shows for <c>?added=&lt;id&gt;</c> (Today and All share it): the line of the item just made, the plain toast when the item cannot be read, nothing when the address has no <c>added</c>.</summary>
    public static async ValueTask<IComponent?> Read(PageContext c, ReadItemRow readRow)
    {
        if (c.QueryGuid("added") is not { } id) return null;
        if (await c.Run(readRow, id) is { Ok: true } read && read.Value.Items.Items.Count > 0) return new CapturedLine(read.Value.Items.Items[0], read.Value.Today);
        return new Toast(new T("hint.captured"));
    }

    public void Write(ref Html h)
    {
        new Toast(new What(row, today), new HintAction("/items/" + row.Id.ToString("D"), "hint.captured_view")).Write(ref h);
    }

    private sealed class What(ItemRow row, DateOnly today) : IComponent
    {
        public void Write(ref Html h)
        {
            string? day = null;
            if (row.DueOn is { } due)
            {
                Span<char> b = stackalloc char[Format.BufferSize];
                day = new string(b[..Format.ShortDate(b, due, today, h.Texts.Format)]);
            }
            h.T("hint.captured_what", "what", CaptureHint.What(row.Title, day, row.Time, row.AreaName));
        }
    }
}

/// <summary>One "…" per step of a project (F31): up, down and remove in a small menu, so the title has the whole line (three icons squeezed it onto two lines at 375 px).</summary>
internal static class StepMenu
{
    public static void Write(ref Html h, string action, Guid line, int k, int count, string here)
    {
        var id = line.ToString("D");
        var items = new List<MenuItem>(3);
        if (k > 0) items.Add(MenuItem.Post("lines.up", action, "up", false, ("do", "up"), ("line", id), ("next", here)));
        if (k < count - 1) items.Add(MenuItem.Post("lines.down", action, "down", false, ("do", "down"), ("line", id), ("next", here)));
        items.Add(MenuItem.Post("lines.remove", action, Ic.Trash, true, ("do", "delete"), ("line", id), ("next", here)));
        new Menu("lines.step_menu", [.. items]).Write(ref h);
    }
}
