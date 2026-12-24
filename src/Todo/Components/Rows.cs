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

/// <summary>The task cell of a row: the base's <see cref="TickCell"/>, or, for a row that cannot be ticked, a plain icon and the title (<see cref="Static"/>).</summary>
internal static class TaskCell
{
    /// <summary>The ring's tone by priority: 1 red, 2 plain, 3 accent.</summary>
    public static TickTone Tone(int priority) => priority switch { 1 => TickTone.Danger, 3 => TickTone.Accent, _ => TickTone.Plain };

    /// <summary>The row's id on the page, <c>item-&lt;id&gt;</c>, where a tick leads back to.</summary>
    public static string Anchor(Guid id) => "item-" + id.ToString("D");

    /// <summary>A row that cannot be ticked (the person may not write): a plain icon in the room of the ring and the title at the edge of the other rows (<see cref="Todo.Pages.NameCell"/>); a phone says the meta line under it.</summary>
    public static void Static(ref Html h, string icon, string title, string href, bool done, TickPart[] meta, string? anchor = null) =>
        Todo.Pages.NameCell.Write(ref h, new Icon(icon), done ? new Muted(new Text(title)) { Inline = true } : new Text(title), href, sub: meta.Length > 0 ? new OnlyPhone(new MetaLine(meta)) : null, anchor: anchor);

    /// <summary>The parts of a meta line as the base's quiet words and badges, for a row without the base's tick cell.</summary>
    private sealed class MetaLine(TickPart[] parts) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Small); h.Class("cluster"u8);
            foreach (var p in parts)
            {
                if (p.Kind == TickPartKind.Label) { Badge.OfCategory(p.Text, p.Colour).Write(ref h); continue; }
                var words = new Text(p.Text);
                new Muted(p.Icon is { } icon ? new El(Tag.Span, new Icon(icon), words).Class("line") : words) { Inline = true }.Write(ref h);
            }
            h.Close(Tag.Small);
        }
    }
}

/// <summary>The actions of a row of the lists (ENTSCHEIDUNGEN 22.12.: a computer shows them as icons, delete last; every row also has its menu, which is the "⋮" of a phone).</summary>
internal static class RowDo
{
    public static void Icons(ref Html h, Guid id, bool done, string back)
    {
        // Two parts in every row, so the table keeps room for two icons. "Move" is a link button of 40 px on a computer (RowAction.Link opens no dialog) and an icon of 28 px on a tablet, where it goes to the page;
        // a done row has the base's gap (34 px inside a part) in its place. The gap stands in the other part each time: 40 + 4 = 34 + 10 and 28 + 10 = 34 + 4, so the bins of all rows stand under each other.
        var next = Todo.Pages.BulkIds.NextPart(back);
        var gap = Todo.Pages.GBits.Words((ref Html w) => RowAction.Gap(ref w));
        IComponent first = done ? new OnlyPhone(gap)
            : new OnlyWide(new LinkButton("/items/bulk/move?id=" + id.ToString("D") + next, "bulk.move", ButtonKind.Quiet) { IconName = Ic.Calendar, IconOnly = true, Mini = true, Dialog = true });
        IComponent beside = done ? new OnlyWide(gap)
            : new OnlyPhone(Todo.Pages.GBits.Words((ref Html w) => RowAction.Link(ref w, "/items/bulk/move?id=", id, next, "bulk.move", Ic.Calendar)));
        first.Write(ref h);
        new El(Tag.Span, beside, Todo.Pages.GBits.Words((ref Html w) => RowAction.Post(ref w, "/items/bulk?id=", id, "", "common.delete", Ic.Trash, RowKind.Danger, "do", "delete", back))).Class("line").Write(ref h);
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
