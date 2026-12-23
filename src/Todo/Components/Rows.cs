using System.Globalization;
using System.Net;
using System.Text;
using Base.Ui;
using Todo.Data;
using Todo.Services;

namespace Todo.Components;

/// <summary>A text of the page as a plain string, for a part of the base that takes words and encodes them itself (<see cref="TickPart"/>, <see cref="Choice"/>).</summary>
internal static class PlainText
{
    public static string Of(TextSet texts, string key, params ReadOnlySpan<(string Name, string Value)> values) => Fill(texts.Get(key), values);

    public static string Plural(TextSet texts, string key, int n) => Fill(texts.GetPlural(key, n), [("n", n.ToString(CultureInfo.InvariantCulture))]);

    // the catalogue holds its texts encoded for HTML; the part encodes what it is given, so the text is decoded first and the words are put in raw
    private static string Fill(byte[] text, ReadOnlySpan<(string Name, string Value)> values)
    {
        var filled = WebUtility.HtmlDecode(Encoding.UTF8.GetString(text));
        foreach (var (name, value) in values) filled = filled.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return filled;
    }
}

/// <summary>The task cell of a row: the base's <see cref="TickCell"/>, or, for a row that cannot be ticked, a round mark (<see cref="Lead"/>) with the title as a link (the base's tick cell has no such state yet).</summary>
internal static class TaskCell
{
    /// <summary>The ring's tone by priority: 1 red, 2 plain, 3 accent.</summary>
    public static TickTone Tone(int priority) => priority switch { 1 => TickTone.Danger, 3 => TickTone.Accent, _ => TickTone.Plain };

    /// <summary>The row's id on the page, <c>item-&lt;id&gt;</c>, where a tick leads back to.</summary>
    public static string Anchor(Guid id) => "item-" + id.ToString("D");

    public static void Static(ref Html h, string icon, string title, string href, bool done, TickPart[] meta)
    {
        var words = new List<IComponent> { new El(Tag.A, new Text(title)).Set(Attr.Href, href) };
        if (done) words.Add(Badge.Ok("today.state.done"));
        if (meta.Length > 0) words.Add(new Muted(new Text(string.Join(" · ", meta.Select(m => m.Text)))));
        new El(Tag.Span, new Lead(icon), new El(Tag.Span, [.. words]).Class("stack").Class("s")).Class("line").Write(ref h);
    }
}

/// <summary>The actions of a row of the lists (ENTSCHEIDUNGEN 22.12.: a computer shows them as icons, delete last; every row also has its menu, which is the "⋮" of a phone).</summary>
internal static class RowDo
{
    public static void Icons(ref Html h, Guid id, bool done, string back)
    {
        if (done) RowAction.Gap(ref h);
        else RowAction.Link(ref h, "/items/bulk/move?id=", id, Todo.Pages.BulkIds.NextPart(back), "bulk.move", Ic.Calendar);
        RowAction.Post(ref h, "/items/bulk?id=", id, "", "common.delete", Ic.Trash, RowKind.Danger, "do", "delete", back);
    }

    public static TableMenu<TRow> Menu<TRow>(Func<TRow, Guid> id, bool canWrite, string back)
    {
        var open = MenuItem.Link("items.open_page", "/items/" + TableMenu<TRow>.IdMark, Ic.Eye);
        if (!canWrite) return new(id, open);
        var next = Todo.Pages.BulkIds.NextPart(back);
        return new(id, open,
            MenuItem.Link("common.edit", "/items/" + TableMenu<TRow>.IdMark + "/edit", Ic.Edit, dialog: true),
            MenuItem.Link("bulk.move", "/items/bulk/move?id=" + TableMenu<TRow>.IdMark + next, Ic.Calendar, dialog: true),
            MenuItem.Link("bulk.area", "/items/bulk/area?id=" + TableMenu<TRow>.IdMark + next, Ic.Grid, dialog: true),
            MenuItem.Link("bulk.person", "/items/bulk/person?id=" + TableMenu<TRow>.IdMark + next, Ic.User, dialog: true),
            MenuItem.Link("later.title", "/items/" + TableMenu<TRow>.IdMark + "/later", Ic.Clock, dialog: true),
            MenuItem.Separator(),
            MenuItem.Post("common.delete", "/items/bulk", Ic.Trash, true, ("do", "delete"), ("id", TableMenu<TRow>.IdMark), ("next", TableMenu<TRow>.HereMark)));
    }
}

/// <summary>The columns a wide table shows beside what Today has: how it comes back or how far it is, and its labels (a narrow table folds them away; a phone says them in the meta line).</summary>
internal static class ItemColumns
{
    public static void Repeats(ref Html h, ItemRow i)
    {
        if (i.Under is { } project) { h.Text(project); if (i.StepOf > 0) { h.Text(" · "); h.T("kind.step_of", [("n", i.StepNo), ("of", i.StepOf)]); } }
        else ItemCells.Progress(ref h, i);
    }

    public static void Labels(ref Html h, ItemRow i, RowLabels labels)
    {
        foreach (var l in labels.For(i.Id)) { h.Gap(); Badge.OfCategory(l.Name, l.Colour).Write(ref h); }
        if (i.Google) { h.Gap(); Badge.OfText("Google").Write(ref h); }
    }
}
