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

    /// <summary>A row that cannot be ticked (no write right, a line already done): a plain icon in the room of the ring and the title at the edge of the other rows (<see cref="NameCell"/>).</summary>
    public static void Static(ref Html h, string icon, string title, string href, bool done, string? anchor = null) =>
        new NameCell(new Icon(icon), done ? new Muted(new Text(title)) { Inline = true } : new Text(title), href) { Id = anchor }.Write(ref h);
}

/// <summary>The end of a row that can be marked: its star, and the hidden check box of the marking form (<see cref="Marking.Form"/>) that the base's row gestures tick. Board.js puts the box where the base's ground of a marked row reads it.</summary>
internal sealed class MarkBox(IComponent end, Guid item, string title) : IComponent
{
    public void Write(ref Html h)
    {
        end.Write(ref h);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Class("rg-tick"u8); h.Set(Attr.FormId, Marking.Form); h.Set(Attr.NameOf, "id"); h.Set(Attr.Value, item.ToString("D"));
        h.Set(Attr.AriaLabel, title); h.Flag(Attr.Hidden);
    }
}
