using Base.Ui;

namespace Todo.Components;

/// <summary>
/// "Aufgabe hinzufügen" above the base's pill on a phone (v3 ".addbar"), on Today, Eingang and Demnächst. For now it opens the form of a new task (the quick-add sheet is a later slice); a wide screen hides it (the add row at the top of the
/// list is there instead, <see cref="Todo.Pages.CaptureBar"/>). Fixed above the pill by app.css, which also keeps room under the list for it.
/// </summary>
internal sealed class AddBar(string href = "/items/new?kind=task") : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Class("add-bar"u8); h.Set(Attr.Href, href);
        h.Open(Tag.Span); h.Class("plus"u8); Icon.Write(ref h, Ic.Plus); h.Close(Tag.Span);
        h.T("up.add");
        h.Close(Tag.A);
    }
}
