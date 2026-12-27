using Base.Ui;
using Todo.Pages;

namespace Todo.Ai;

/// <summary>
/// The weekly card on Today (docs/ARCHITECTURE.md, section 13): what has been lying around or is late again and again, each with the AI's sentence (when it gave one) and its steps as keys with words that edit the item itself: today, in a week, or archive. An archived line stays on the
/// card until it is put back (also after its week). No script: every step is a form post that leads back to <c>next</c>.
/// </summary>
internal sealed class WeekCardPart(WeekEntry[] entries, string next) : IComponent
{
    public void Write(ref Html h) => new Card("tai.week.title", new RowList([.. entries.Select(Row)])) { Id = "week-card" }.Write(ref h);

    private IComponent Row(WeekEntry e)
    {
        var sub = GBits.Words((ref Html h) =>
        {
            h.Plural(e.Reason == "late" ? "tai.week.late" : "tai.week.lying", e.Days);
            if (e.State == "dropped") { h.Text(" · "); h.T("tai.week.dropped"); }
        });
        IComponent[] acts = e.State == "dropped" ? [Act(e, "restore", "tai.week.restore", Ic.Undo)] :
            [.. e.Chore ? (IComponent[])[] : [Act(e, "today", "tai.week.today", Ic.Calendar)],          // a chore has no "today" (owner, 13 Dec): only "later" and "drop"
             Act(e, "later", "tai.week.later", Ic.Clock), Act(e, "drop", "tai.week.drop", Ic.Archive)];
        // the keys stand under the task and say in words what they do: three signs alone nobody understood
        var keys = GBits.Cluster(acts);
        return new Base.Ui.ListRow(null, new El(Tag.A, new Text(e.Title)).Set(Attr.Href, "/items/" + e.ItemId.ToString("D")), sub)
        {
            Extra = e.Hint is { } hint ? [new El(Tag.Span, new Text(hint)), keys] : [keys],          // the hint is text, never markup (SEC-05): the writer escapes it
        };
    }

    private PostButton Act(WeekEntry e, string act, string key, string icon) =>
        new("/ai/week/" + e.Id.ToString("D"), key) { Mini = true, Fields = [("act", act), ("next", next)] };
}
