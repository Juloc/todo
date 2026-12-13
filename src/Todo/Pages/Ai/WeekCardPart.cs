using Base.Ui;
using Todo.Components;

namespace Todo.Ai;

/// <summary>
/// The weekly card on Today (docs/ARCHITECTURE.md, section 13): what has been lying around or is late again and again, each with the AI's sentence (when it gave one) and three buttons that edit the item itself: today, in a week, or archive. An archived line stays on the card
/// until it is put back (also after its week), with a button to put it back. Plain markup of the base's classes; no script, every button is a form post that leads back to <c>next</c>.
/// </summary>
internal sealed class WeekCardPart(WeekEntry[] entries, string next) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("stack"u8); h.Set(Attr.Id, "week-card");
        h.Open(Tag.H2); h.Class("section-title"u8); h.T("tai.week.title"); h.Close(Tag.H2);
        h.Open(Tag.P); h.Class("muted"u8); h.Class("small"u8); h.T("tai.week.sub"); h.Close(Tag.P);
        h.Open(Tag.Ul); h.Class("list"u8); h.Class("lines"u8);
        foreach (var e in entries)
        {
            h.Open(Tag.Li); h.Class("row"u8);
            h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
            h.Open(Tag.A); h.SetUrl(Attr.Href, "/items/", e.ItemId); h.Text(e.Title); h.Close(Tag.A);
            h.Open(Tag.Span); h.Class("muted"u8); h.Class("small"u8);
            h.Plural(e.Reason == "late" ? "tai.week.late" : "tai.week.lying", e.Days);
            if (e.State == "dropped") { h.Text(" · "); h.T("tai.week.dropped"); }
            h.Close(Tag.Span);
            if (e.Hint is { } hint) { h.Open(Tag.Span); h.Text(hint); h.Close(Tag.Span); }          // text, never markup (SEC-05): the writer escapes it
            h.Open(Tag.Div); h.Class("cluster"u8);
            if (e.State == "dropped") Act(ref h, e, "restore", "tai.week.restore", null);
            else
            {
                if (!e.Chore) Act(ref h, e, "today", "tai.week.today", Ic.Check);          // a chore has no "today" (owner, 13 Dec): only "later" and "drop"
                Act(ref h, e, "later", "tai.week.later", Ic.Clock);
                Act(ref h, e, "drop", "tai.week.drop", Ic.Trash);
            }
            h.Close(Tag.Div);
            h.Close(Tag.Div);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }

    private void Act(ref Html h, WeekEntry e, string act, string key, string? icon) =>
        PostButton.Write(ref h, "/ai/week/", e.Id, "", key, ButtonKind.Quiet, icon, false, ("act", act), ("next", next));
}
