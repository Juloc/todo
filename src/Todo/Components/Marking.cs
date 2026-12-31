using Base.Ui;

namespace Todo.Components;

/// <summary>
/// Marking several tasks on a board (the base's <see cref="CardMarks"/>): the form the cards' boxes belong to and the acts of the bar of chosen rows. A marked post says so, and only the household's and
/// the person's own items are changed by it.
/// </summary>
internal static class Marking
{
    public static readonly CardMarks Cards = new("bulk");

    public static IComponent Form(string next) => new Base.Ui.Form("/items/bulk", new HiddenField("next", next), new HiddenField("marked", "1")) { Id = Cards.FormId, Layout = "line" };

    /// <summary>"Done" and "Delete" post the form; day, person and area open their question over the page (the base adds the marked ids to their address).</summary>
    public static IComponent[] Acts(string next) =>
    [
        new Button("bulk.done", ButtonKind.Tonal) { IconName = Ic.Check, FormId = Cards.FormId, Name = "do", Value = "done" },
        Ask("move", Ic.Calendar, next),
        Ask("person", Ic.User, next),
        Ask("area", Ic.Folder, next),
        new Button("common.delete", ButtonKind.Danger) { IconName = Ic.Trash, FormId = Cards.FormId, Name = "do", Value = "delete" },
    ];

    private static LinkButton Ask(string act, string icon, string next) =>
        new("/items/bulk/" + act + "?next=" + Uri.EscapeDataString(next), "bulk." + act, ButtonKind.Tonal) { IconName = icon, Dialog = true };
}
