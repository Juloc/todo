using Base.Ui;
using Todo.Pages;

namespace Todo.Components;

/// <summary>
/// Marking several tasks on a board: a long press, Ctrl or Shift and a click (the base's <c>b-rowgestures</c>, which only ticks the rows' boxes; the Shift range is Board.js). The base's bar of chosen rows then
/// counts them and holds the acts. Without script nothing of it shows.
/// </summary>
internal sealed class Marking(string next) : IComponent
{
    public const string Form = "bulk";

    public void Write(ref Html h)
    {
        new Base.Ui.Form("/items/bulk", new HiddenField("next", next), new HiddenField("marked", "1")) { Id = Form, Layout = "line" }.Write(ref h);
        h.Use("c/RowGestures.css");
        h.Use("c/RowGestures.js");
        h.Use("p/Board.js");
        h.Open(Tag.BRowGestures); h.Set(Attr.Data("list"), "main"); h.Set(Attr.Data("form"), Form); h.Set(Attr.Data("act"), "do"); h.Set(Attr.Hidden, ""); h.Close(Tag.BRowGestures);
    }

    /// <summary>The acts of the bar: "Done" and "Delete" post the form; day, person and area open their question over the page (Board.js adds the marked ids to their address).</summary>
    public static IComponent[] Acts(string next) =>
    [
        new Button("bulk.done", ButtonKind.Tonal) { IconName = Ic.Check, FormId = Form, Name = "do", Value = "done" },
        Ask("move", Ic.Calendar, next),
        Ask("person", Ic.User, next),
        Ask("area", Ic.Folder, next),
        new Button("common.delete", ButtonKind.Danger) { IconName = Ic.Trash, FormId = Form, Name = "do", Value = "delete" },
    ];

    private static LinkButton Ask(string act, string icon, string next) =>
        new("/items/bulk/" + act + "?next=" + Uri.EscapeDataString(next), "bulk." + act, ButtonKind.Tonal) { IconName = icon, Dialog = true };
}
