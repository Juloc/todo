using Base.Ui;
using Todo.Data;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The labels of the rows a page shows, read in ONE call for all its row ids (<see cref="ReadRowExtras"/>, the statement of <see cref="ReadItemLabels"/>; never one read per row). Only labels the reader may use come back (a private label of another person never does).
/// A page keeps one of these and hands it to the row writers.
/// </summary>
internal sealed class RowLabels
{
    public static readonly RowLabels None = new([]);
    private readonly Dictionary<Guid, ItemLabel[]> _by;

    private readonly Dictionary<Guid, SlotSpan> _slots;

    private RowLabels(Dictionary<Guid, ItemLabel[]> by, Dictionary<Guid, SlotSpan>? slots = null) { _by = by; _slots = slots ?? []; }

    /// <summary>The labels of the rows and, with <paramref name="slots"/>, the reader's own planned slots ("im Kalender").</summary>
    public static RowLabels Of(IEnumerable<ItemLabel> labels, IEnumerable<ItemSlot>? slots = null) =>
        new(labels.GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.ToArray()), slots?.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.First().Span));

    /// <summary>The slot calendar planned this item into for the reader, or null.</summary>
    public SlotSpan? Slot(Guid item) => _slots.TryGetValue(item, out var s) ? s : null;

    /// <summary>The one call of a list page for its rows' labels (and the usable labels or the capture words when asked); a failure to read them never takes the page with it.</summary>
    public static async ValueTask<RowExtras> Read(PageContext c, ReadRowExtras read, IEnumerable<Guid> ids, bool list = false, bool words = false)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0 && !list && !words) return RowExtras.None;
        var result = await c.Run(read, new RowExtrasQuery(distinct, list, words));
        return result.Ok ? result.Value : RowExtras.None;
    }

    public ItemLabel[] For(Guid item) => _by.TryGetValue(item, out var l) ? l : [];

    /// <summary>The small chips after the title on a wide screen (a phone says them in the meta line, app.css hides these there).</summary>
    public void WriteChips(ref Html h, Guid item)
    {
        var labels = For(item);
        if (labels.Length == 0) return;
        h.Open(Tag.Span); h.Class("tick-labels"u8);
        foreach (var l in labels) Chip(ref h, l);
        h.Close(Tag.Span);
    }

    public static void Chip(ref Html h, ItemLabel l)
    {
        h.Open(Tag.Span); h.Class("label-chip"u8); h.Class("cat-soft"u8); h.Class(Cat(l.Colour));
        h.Text(l.Name);
        h.Close(Tag.Span);
    }

    public static string Cat(int colour) => "cat-" + (colour is >= 0 and <= 9 ? colour : 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
