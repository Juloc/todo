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

    /// <summary>A row that cannot be ticked (no write right, a line already done): a plain icon in the room of the ring and the title at the edge of the other rows (<see cref="Todo.Pages.NameCell"/>).</summary>
    public static void Static(ref Html h, string icon, string title, string href, bool done, string? anchor = null) =>
        Todo.Pages.NameCell.Write(ref h, new Icon(icon), done ? new Muted(new Text(title)) { Inline = true } : new Text(title), href, anchor: anchor);
}
