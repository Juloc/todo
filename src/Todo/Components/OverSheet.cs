using Base.Ui;

namespace Todo.Components;

/// <summary>
/// STOPGAP for the base (CODE-07, DIALOG-01): the dialog over the page it was asked from. <see cref="DialogCard"/> is a page of its own (<c>sheet as-page</c>); the owner's mockup "New" shows the same dialog
/// over the list: a window in the middle on a computer, a sheet from below on a phone, the list dimmed behind and still usable. It is the base's own <c>.sheet</c> and <c>.sheet-scrim</c>, written by the server
/// as part of the list (<c>/items?new=task</c>), so it works without script and closing is a link back to the list. Told to the base chief chat as a missing option of <see cref="DialogCard"/>.
/// </summary>
internal sealed class OverSheet(string titleKey, string closeHref, IComponent[] body, IComponent[] end) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("kit.js");        // Escape follows the cross of the head
        h.Open(Tag.Div); h.Class("sheet-scrim"u8); h.Close(Tag.Div);
        h.Open(Tag.Dialog); h.Class("sheet"u8); h.Class("size-l"u8);
        h.Set(Attr.AriaLabelledBy, "sheet-title"); h.Flag(Attr.Open);
        h.Open(Tag.Div); h.Class("sheet-head"u8);
        h.Open(Tag.H1); h.Class("sheet-title"u8); h.Set(Attr.Id, "sheet-title"); h.T(titleKey); h.Close(Tag.H1);
        new LinkButton(closeHref, "common.close", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true }.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("sheet-body"u8);
        foreach (var b in body) b.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("sheet-foot"u8);
        h.Open(Tag.Div); h.Class("sheet-foot-end"u8); foreach (var e in end) e.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Dialog);
    }
}
