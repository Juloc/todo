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

/// <summary>The task cell of a row: the base's <see cref="TickCell"/>, or, for a row that cannot be ticked, the same cell with a plain icon (<see cref="Static"/>).</summary>
internal static class TaskCell
{
    /// <summary>The ring's tone by priority: 1 red, 2 plain, 3 accent.</summary>
    public static TickTone Tone(int priority) => priority switch { 1 => TickTone.Danger, 3 => TickTone.Accent, _ => TickTone.Plain };

    /// <summary>The row's id on the page, <c>item-&lt;id&gt;</c>, where a tick leads back to.</summary>
    public static string Anchor(Guid id) => "item-" + id.ToString("D");

    /// <summary>A row that cannot be ticked: the base's tick cell with a plain icon where the ring is, so title, left edge and meta line are those of the other rows. Stopgap until the base's <see cref="TickCell"/> has this state (CODE-07).</summary>
    public static void Static(ref Html h, string icon, string title, string href, bool done, TickPart[] meta, bool compact = false, string? anchor = null)
    {
        h.Open(Tag.Span); h.Class("tick-cell"u8);
        if (done) h.Class("is-done"u8);
        if (compact) h.Class("compact"u8);
        if (anchor is not null) h.Set(Attr.Id, anchor);
        h.Open(Tag.Span); h.Class("tick-slot"u8); Icon.Write(ref h, icon); h.Close(Tag.Span);
        h.Open(Tag.A); h.Class("tick-main"u8); h.Set(Attr.Href, href);
        h.Open(Tag.Span); h.Class("tick-title"u8); if (done) h.Class("done"u8); h.Text(title); h.Close(Tag.Span);
        if (meta.Length > 0)
        {
            h.Open(Tag.Span); h.Class("tick-sub"u8);
            foreach (var p in meta)
            {
                h.Open(Tag.Span);
                if (p.Kind == TickPartKind.Late) h.Class("late-text"u8);
                else if (p.Kind == TickPartKind.Accent) h.Class("tm"u8);
                else if (p.Kind == TickPartKind.Label) { h.Class("badge"u8); h.Class("cat-soft"u8); h.Class(RowLabels.Cat(p.Colour)); }
                if (p.Icon is { } mark) Icon.Write(ref h, mark);
                h.Text(p.Text);
                h.Close(Tag.Span);
            }
            h.Close(Tag.Span);
        }
        h.Close(Tag.A);
        h.Close(Tag.Span);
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
    public static void Repeats(ref Html h, ItemRow i, bool sayTurn = true)
    {
        if (i.Under is { } project) { h.Text(project); if (i.StepOf > 0) { h.Text(" · "); h.T("kind.step_of", [("n", i.StepNo), ("of", i.StepOf)]); } }
        else ItemCells.Progress(ref h, i, sayTurn);
    }

    /// <summary>The room of the labels column in pixels (<see cref="ColumnWidth.Medium"/> less the cell's padding), and what a badge and the "+n" take in it.</summary>
    private const double Room = 168, Plus = 36;

    private static double Width(string name) => 18 + 6.5 * name.Length;

    /// <summary>How many of the names stand in the column; the rest is said as "+n". Always at least one (a name too long for the room is shortened inside its badge).</summary>
    public static int Fitting(IReadOnlyList<string> names)
    {
        var used = 0.0;
        var all = names.Sum(n => Width(n) + 6) - 6;
        if (all <= Room) return names.Count;
        var k = 0;
        while (k < names.Count && used + Width(names[k]) <= Room - Plus) used += Width(names[k++]) + 6;
        return Math.Max(1, k);
    }

    public static void Labels(ref Html h, ItemRow i, RowLabels labels)
    {
        var all = labels.For(i.Id);
        var names = all.Select(l => l.Name).ToList();
        if (i.Google) names.Add("Google");
        if (names.Count == 0) { h.Text("–"); return; }
        var shown = Fitting(names);
        var max = (int)((Room - (shown < names.Count ? Plus : 0) - 18) / 6.5);
        for (var k = 0; k < shown; k++)
        {
            var name = names[k].Length > max ? names[k][..(max - 1)] + "…" : names[k];
            h.Gap();
            if (k < all.Length) Badge.OfCategory(name, all[k].Colour).Write(ref h); else Badge.OfText(name).Write(ref h);
        }
        if (shown < names.Count) { h.Gap(); Badge.OfText("+" + (names.Count - shown).ToString(System.Globalization.CultureInfo.InvariantCulture)).Write(ref h); }
    }
}
