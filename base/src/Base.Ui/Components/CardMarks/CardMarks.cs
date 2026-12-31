namespace Base.Ui;

/// <summary>
/// Marking several task cards (decision 1170): a mouse with Ctrl or Shift and a click, a long press, a right click, the keyboard (Space on the box, Escape, Ctrl+A), and a key of the page that starts it
/// (<see cref="StartKey"/>). While cards are marked, a tap marks, each card shows its check box in the place of the round done key and a marked one stands on the chosen ground of a table's row.
/// The boxes belong to the form <paramref name="formId"/>, which the page writes itself; the bar of chosen rows is the page's <see cref="ActionBar.SelectionForm"/>, and a link among its
/// <see cref="ActionBar.SelectionActions"/> gets the marked values added to its address (<c>id=…&amp;id=…</c>). Name it on <see cref="ColumnBoard.Marks"/> or <see cref="TaskCards.Marks"/> and give each row
/// <see cref="TaskRow.Mark"/> = <see cref="Row"/>. Without script there is no marking.
/// </summary>
public sealed class CardMarks(string formId)
{
    public string FormId => formId;

    /// <summary>The name of the boxes and of the values in a link's address.</summary>
    public string Name { get; init; } = "id";

    /// <summary>One card that can be marked; <paramref name="marked"/>: it comes marked (a link that leads to the list with one card chosen).</summary>
    public RowMark Row(string value, bool marked = false) => new(formId, Name, value, marked);

    /// <summary>The key of the page that starts marking (and ends it again), for the page's <see cref="ActionBar"/>.</summary>
    public LinkButton StartKey() => new("#" + formId + "-marks", "marks.start", ButtonKind.Tonal) { IconName = Ic.CheckCircle };

    internal void Write(ref Html h)
    {
        h.Use("c/CardMarks.css");
        h.Use("c/CardMarks.js");
        h.Use("c/Menu.js");
        h.Open(Tag.BCardMarks); h.Set(Attr.Data("form"), formId); h.Set(Attr.Data("name"), Name);
        h.AttrT(Attr.Data("start"), "marks.start"); h.AttrT(Attr.Data("off"), "marks.off"); h.AttrT(Attr.Data("open"), "marks.open");
        h.Set(Attr.Hidden, "");
        h.Close(Tag.BCardMarks);
    }
}

/// <summary>A card's box of the marking (<see cref="CardMarks.Row"/>).</summary>
public sealed record RowMark
{
    internal RowMark(string form, string name, string value, bool marked) => (Form, Name, Value, Marked) = (form, name, value, marked);

    internal string Form { get; }
    internal string Name { get; }
    internal string Value { get; }
    internal bool Marked { get; }
}
