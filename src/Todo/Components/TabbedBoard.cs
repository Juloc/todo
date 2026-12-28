using System.Globalization;
using Base.Ui;

namespace Todo.Components;

/// <summary>One tab: where it leads, its coloured sign, its words, its number (null: none).</summary>
internal sealed record TabItem(string Href, IComponent Mark, IComponent Words, int? Count, bool Current);

/// <summary>
/// The base's <c>TabPanel</c> with a row of tabs of this app's own: the base's <c>NavLink</c> cannot carry a coloured sign and a number (asked for in the base). The markup and the classes (<c>tabbar</c>, <c>tabbar-item</c>,
/// <c>tabbar-note</c>) are the base's, so the look and the swiping row (<c>Swipe.js</c>) are too. A tab is a plain link that loads its page (the owner, 28 Dec: no page that changes itself by script). The panel is the part "board", so a tick swaps the numbers with the rows.
/// </summary>
internal sealed class TabbedBoard(string labelKey, TabItem[] tabs, IComponent[] body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("c/Tabs.css"); h.Use("c/TabPanel.css"); h.Use("c/Swipe.js"); h.Use("c/Swap.js");
        h.Open(Tag.Section); h.Class("tab-panel"u8); h.Class("tdb-tabs"u8); h.Set(Swap.PartAttr, "board");
        h.Open(Tag.Nav); h.Class("tabbar"u8); h.Class("swipe"u8); h.AttrT(Attr.AriaLabel, labelKey);
        foreach (var t in tabs)
        {
            h.Open(Tag.A); h.Class("tabbar-item"u8); h.Set(Attr.Href, t.Href);
            if (t.Current) h.Set(Attr.AriaCurrent, "page");
            t.Mark.Write(ref h);
            h.Open(Tag.Span); t.Words.Write(ref h); h.Close(Tag.Span);
            if (t.Count is { } n) { h.Open(Tag.Span); h.Class("tabbar-note"u8); h.Text(n.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Span); }
            h.Close(Tag.A);
        }
        h.Open(Tag.BSwipe); h.Close(Tag.BSwipe);
        h.Close(Tag.Nav);
        new RowEnds().Write(ref h);
        h.Open(Tag.Div); h.Class("tab-panel-body"u8); h.Class("stack"u8);
        foreach (var c in body) c.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }
}
