using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>What the list All, its panel and the item's page write alike: the kind in words, how it comes back or how far it is, who it is for. Written straight into the buffer, like the base's tables.</summary>
internal static class ItemCells
{
    public static string KindKey(ItemRow i) => i.Kind switch { "list" => "kind.list", "project" => "kind.project", "chore" => "kind.chore", _ => "kind.task" };

    public static string KindIcon(ItemRow i) => i.Kind switch { "list" => Ic.List, "project" => Ic.Folder, "chore" => Ic.Refresh, _ => Ic.CheckCircle };

    /// <summary>The kind as a tag with its symbol and its word (UI rule C2: a word, never a symbol alone).</summary>
    public static void KindBadge(ref Html h, ItemRow i)
    {
        h.Open(Tag.Span); h.Class("badge"u8); h.Class("no"u8); h.Class("fixed"u8);
        Icon.Write(ref h, KindIcon(i));
        h.T(KindKey(i));
        h.Close(Tag.Span);
    }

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

/// <summary>The facts of an item as rows with a small icon (v3 ".fr"): Fällig (late in red), Wiederholung or Fortschritt, Bereich, Für, Dauer, Labels. A fact that is empty is left out.</summary>
internal sealed class ItemFactRows(ItemView v) : IComponent
{
    private static void Row(ref Html h, string icon, string key)
    {
        h.Open(Tag.Div); h.Class("fr"u8);
        Icon.Write(ref h, icon);
        h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt);
        h.Open(Tag.Dd);
    }

    private static void End(ref Html h) { h.Close(Tag.Dd); h.Close(Tag.Div); }

    public void Write(ref Html h)
    {
        var i = v.Item;
        h.Open(Tag.Dl); h.Class("facts-i"u8);
        if (v.Due is { } due)
        {
            Row(ref h, Ic.Clock, "items.col.due");
            if (v.LateDays > 0) { h.Open(Tag.Span); h.Class("late-text"u8); h.ShortDate(due); h.Text(" · "); h.Plural("row.late", v.LateDays); h.Close(Tag.Span); }
            else if (due == v.Today) h.T("item.today");
            else h.ShortDate(due);
            if (i.Time is { } at) { h.Text(", "); Bits.Time(ref h, at); }
            if (i.Paused) { h.Text(" · "); h.T("item.paused"); }
            End(ref h);
        }
        if (i.Kind == "chore") { Row(ref h, Ic.Refresh, "item.f.repeat"); ItemCells.Progress(ref h, i); End(ref h); }
        else if (i.Kind is "list" or "project")
        {
            Row(ref h, Ic.List, "panel.progress");
            if (i.LinesTotal > 0) h.T("kind.n_of", [("n", i.LinesDone), ("of", i.LinesTotal)]);      // F29: "1 von 3", as Alle says it
            else h.T("lines.none_yet");
            End(ref h);
        }
        if (i.AreaName is { } area) { Row(ref h, IconSprite.Has(i.AreaIcon ?? "") ? i.AreaIcon! : "home", "items.col.area"); h.Text(area); End(ref h); }
        Row(ref h, Ic.User, "items.col.whose"); ItemCells.WhoText(ref h, v); End(ref h);
        if (v.Labels is { Length: > 0 } labels) { Row(ref h, "tag", "item.f.labels"); h.Open(Tag.Span); h.Class("label-chips"u8); foreach (var l in labels) RowLabels.Chip(ref h, l); h.Close(Tag.Span); End(ref h); }
        if (i.Minutes is { } min) { Row(ref h, Ic.Activity, "item.f.duration"); h.T("lines.min", [("n", min)]); End(ref h); }
        h.Close(Tag.Dl);
    }
}

/// <summary>"Verlauf" as one folded line ("zuletzt 3. Dez. · 8-mal"), the history inside (<c>details</c>, no script, v3 last fact).</summary>
internal sealed class HistoryFold(ItemView v, IComponent inside) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Details); h.Class("item-fold"u8);
        h.Open(Tag.Summary);
        Icon.Write(ref h, Ic.Bookmark);
        h.Open(Tag.Span); h.Class("k"u8); h.T("item.history"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("v"u8);
        if (HistoryLine.Of(v.Last?.DoneOn, v.Total) is { } last) { h.ShortDate(last); h.Text(" · "); h.Plural("item.times", v.Total); }
        else h.T("item.never");
        h.Close(Tag.Span);
        Icon.Write(ref h, Ic.Right);
        h.Close(Tag.Summary);
        inside.Write(ref h);
        h.Close(Tag.Details);
    }
}
