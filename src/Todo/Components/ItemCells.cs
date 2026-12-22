using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>What the list All, its panel and the item's page write alike: the kind in words, how it comes back or how far it is, who it is for. Written straight into the buffer, like the base's tables.</summary>
internal static class ItemCells
{
    /// <summary>How a chore comes back ("every 7 days", "turn by turn, every 2 days"), how far a checklist is ("4 of 9") or a project ("step 2 of 7"); a task has none.</summary>
    public static void Progress(ref Html h, ItemRow i)
    {
        switch (i.Kind)
        {
            case "list" when i.LinesTotal > 0: h.T("kind.n_of", [("n", i.LinesDone), ("of", i.LinesTotal)]); break;
            case "project" when i.LinesTotal > 0: h.T("kind.step_of", [("n", Math.Min(i.LinesDone + 1, i.LinesTotal)), ("of", i.LinesTotal)]); break;
            case "chore":
                if (i.Rotates) { h.T("today.rotates"); h.Text(", "); }
                Bits.Rule(ref h, i.Rule);
                break;
            default: h.Text("–"); break;
        }
    }

    /// <summary>Who it is for: a round mark with the initial and the name, else "Household" or "Private" in words.</summary>
    public static void Who(ref Html h, ItemRow i)
    {
        h.Open(Tag.Span); h.Class("who"u8);
        if (i.AssigneeName is { } name) { new Avatar(name).Write(ref h); h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span); }
        else h.T(Bits.Whose(i.Household));
        h.Close(Tag.Span);
    }

    /// <summary>"Privat", "für sam" or nothing, in words: the value of a fact "Für" (never "Haushalt" in a row; a fact line says it).</summary>
    public static void WhoText(ref Html h, ItemView v)
    {
        var i = v.Item;
        if (v.Rota.Length > 0) { h.T("item.who.rota"); h.Text(": "); for (var k = 0; k < v.Rota.Length; k++) { if (k > 0) h.Text(", "); h.Text(v.Rota[k].Name ?? ""); } }
        else if (i.AssigneeName is { } name) h.Text(name);
        else h.T(Bits.Whose(i.Household));
    }
}

/// <summary>The ring and the title of an item with its note under it (the item page and the panel, v3 ".bigtitle" and ".note"): the ring is only a mark, its colour is the priority.</summary>
internal sealed class ItemHead(ItemView v) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("item-title"u8);
        h.Open(Tag.Span); h.Class("ring"u8); h.Class(TodayTable.Priority(v.Item.Priority)); if (ListItems.IsDone(v.Item, v.Today)) h.Class("done"u8); h.Set(Attr.AriaHidden, "true"); if (ListItems.IsDone(v.Item, v.Today)) Icon.Write(ref h, Ic.Check); h.Close(Tag.Span);
        h.Open(Tag.P); h.Class("item-title-text"u8); h.Text(v.Item.Title); h.Close(Tag.P);      // not a heading: the page's one h1 is the page head's (PAGE-01); on a computer it is hidden for the eye and this stands beside the ring
        h.Close(Tag.Div);
        if (v.Note.Length > 0) { h.Open(Tag.P); h.Class("item-note"u8); h.Text(v.Note); h.Close(Tag.P); }
    }
}

/// <summary>The facts of an item as the base's list of facts (<see cref="Facts"/>): Fällig (late in red), Wiederholung or Fortschritt, Bereich, Für, Dauer, Labels. A fact that is empty is left out.</summary>
internal sealed class ItemFactRows(ItemView v) : IComponent
{
    public void Write(ref Html h)
    {
        var i = v.Item;
        List<(string, IComponent)> rows = [];
        if (v.Due is { } due)
            rows.Add(("items.col.due", Todo.Pages.GBits.Words((ref Html w) =>
            {
                if (v.LateDays > 0) { w.Open(Tag.Span); w.Class("late-text"u8); w.ShortDate(due); w.Text(" · "); w.Plural("row.late", v.LateDays); w.Close(Tag.Span); }
                else if (due == v.Today) w.T("item.today");
                else w.ShortDate(due);
                if (i.Time is { } at) { w.Text(", "); Bits.Time(ref w, at); }
                if (i.Paused) { w.Text(" · "); w.T("item.paused"); }
            })));
        if (i.Kind == "chore") rows.Add(("item.f.repeat", Todo.Pages.GBits.Words((ref Html w) => ItemCells.Progress(ref w, i))));
        else if (i.Kind is "list" or "project")
            rows.Add(("panel.progress", Todo.Pages.GBits.Words((ref Html w) =>
            {
                if (i.LinesTotal > 0) w.T("kind.n_of", [("n", i.LinesDone), ("of", i.LinesTotal)]);      // F29: "1 von 3", as Alle says it
                else w.T("lines.none_yet");
            })));
        if (v.PlannedSlot is { } slot)
            rows.Add(("item.f.planned", Todo.Pages.GBits.Words((ref Html w) =>
            {
                w.ShortDate(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.Start, w.Context.Zone).DateTime)); w.Text(" "); w.Clock(slot.Start); w.Text("–"); w.Clock(slot.End);
            })));
        if (i.AreaName is { } area) rows.Add(("items.col.area", new Text(area)));
        rows.Add(("items.col.whose", Todo.Pages.GBits.Words((ref Html w) => ItemCells.WhoText(ref w, v))));
        if (v.Labels is { Length: > 0 } labels)
            rows.Add(("item.f.labels", Todo.Pages.GBits.Words((ref Html w) => { foreach (var l in labels) RowLabels.Chip(ref w, l); })));
        if (i.Minutes is { } min) rows.Add(("item.f.duration", Todo.Pages.GBits.Words((ref Html w) => w.T("lines.min", [("n", min)]))));
        new Facts([.. rows]).Write(ref h);
    }
}

/// <summary>"Verlauf" as the base's fold card ("zuletzt 3. Dez. · 8-mal" in its head), the history inside (<c>details</c>, no script).</summary>
internal sealed class HistoryFold(ItemView v, IComponent inside) : IComponent
{
    public void Write(ref Html h)
    {
        new FoldCard("item.history", inside)
        {
            Lead = new Icon(Ic.Bookmark),
            Values = Todo.Pages.GBits.Words((ref Html w) =>
            {
                if (HistoryLine.Of(v.Last?.DoneOn, v.Total) is { } last) { w.ShortDate(last); w.Text(" · "); w.Plural("item.times", v.Total); }
                else w.T("item.never");
            }),
        }.Write(ref h);
    }
}
