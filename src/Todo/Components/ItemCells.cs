using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>What the list All, its panel and the item's page write alike: the kind in words, how it comes back or how far it is, who it is for. Written straight into the buffer, like the base's tables.</summary>
internal static class ItemCells
{
    /// <summary>How a chore comes back ("every 7 days", "turn by turn, every 2 days"), how far a checklist is ("4 of 9") or a project ("step 2 of 7"); a task has none.</summary>
    public static void Progress(ref Html h, ItemRow i, bool sayTurn = true)
    {
        switch (i.Kind)
        {
            case "list" when i.LinesTotal > 0: h.T("kind.n_of", [("n", i.LinesDone), ("of", i.LinesTotal)]); break;
            case "project" when i.LinesTotal > 0: h.T("kind.step_of", [("n", Math.Min(i.LinesDone + 1, i.LinesTotal)), ("of", i.LinesTotal)]); break;
            case "chore":
                if (i.Rotates && sayTurn) { h.T("today.rotates"); h.Text(", "); }
                Bits.Rule(ref h, i.Rule);
                break;
            default: h.Text("–"); break;
        }
    }

    /// <summary>Who it is for: the name, else "in turn", "Household" or "Private" in words.</summary>
    public static void Who(ref Html h, ItemRow i)
    {
        h.Open(Tag.Span); h.Class("who"u8);
        if (i.AssigneeName is { } name) h.Text(name);
        else h.T(i.Rotates ? "today.rotates" : Bits.Whose(i.Household));
        h.Close(Tag.Span);
    }

    /// <summary>The small tag of a row whose time stands in the calendar (a computer's day column; a phone says it in the meta line). <paramref name="beside"/> is the day that stands next to it: the same day is not said twice.</summary>
    public static void Slot(ref Html h, SlotSpan? slot, DateOnly today, DateOnly? beside = null)
    {
        if (slot is null) return;
        Mark(ref h, Ic.Calendar, new Text(RowMeta.PlannedAt(h.Texts.Format, h.Context.Zone, slot, today, beside)));
    }

    /// <summary>The tag "Zuerst" of a row with a high importance on a computer (its ring is red, and a colour alone says nothing to many); a phone says it in the meta line. False: it has none.</summary>
    public static bool First(ref Html h, ItemRow i)
    {
        if (i.Priority != 1) return false;
        Mark(ref h, Ic.Flag, new T("form.priority.first"));
        return true;
    }

    /// <summary>The tag "pausiert" of a row on a computer; a phone says it in the meta line.</summary>
    public static void Paused(ref Html h, ItemRow i)
    {
        if (i.Paused) Mark(ref h, Ic.Pause, new T("item.paused"));
    }

    /// <summary>A small tag of a row: an icon and a word.</summary>
    private static void Mark(ref Html h, string icon, IComponent words)
    {
        h.Gap();
        Badge.Of(Todo.Pages.GBits.Words((ref Html w) => { Icon.WriteSmall(ref w, icon); words.Write(ref w); })).Write(ref h);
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

/// <summary>The facts of an item for the base's item body (<see cref="ItemSpec.Facts"/>): Fällig (late in red), Wiederholung or Fortschritt, Bereich, Für, Dauer, Priorität, Labels. A fact that is empty is left out; what a tick changes is a part of its own (<see cref="Swaps.Item"/>).</summary>
internal static class ItemDetails
{
    public static ItemFact[] Of(ItemView v)
    {
        var i = v.Item;
        List<ItemFact> rows = [];
        static ItemFact Fact(string key, Todo.Pages.PutWords words) => new(key, Todo.Pages.GBits.Words(words));
        static ItemFact Live(string key, string part, Todo.Pages.PutWords words) => new(key, new SwapPart(part, Todo.Pages.GBits.Words(words)));
        if (ListItems.IsDone(i, v.Today)) rows.Add(Live("items.col.state", "item-state", (ref Html w) => w.T("today.state.done")));
        if (v.Due is { } due)
            rows.Add(Live("items.col.due", "item-due", (ref Html w) =>
            {
                if (v.LateDays > 0) { w.Open(Tag.Span); w.Class("late-text"u8); w.ShortDate(due); w.Text(" · "); w.Plural("row.late", v.LateDays); w.Close(Tag.Span); }
                else if (due == v.Today) w.T("item.today");
                else w.ShortDate(due);
                if (i.Time is { } at) { w.Text(", "); Bits.Time(ref w, at); }
                if (i.Paused) { w.Text(" · "); w.T("item.paused"); }
            }));
        if (i.Kind == "chore") rows.Add(Live("item.f.repeat", "item-progress", (ref Html w) => ItemCells.Progress(ref w, i)));
        else if (i.Kind is "list" or "project")
            rows.Add(Live("panel.progress", "item-progress", (ref Html w) =>
            {
                if (i.LinesTotal > 0) w.T("kind.n_of", [("n", i.LinesDone), ("of", i.LinesTotal)]);      // F29: "1 von 3", as Alle says it
                else w.T("lines.none_yet");
            }));
        if (v.PlannedSlot is { } slot)
            rows.Add(Fact("item.f.planned", (ref Html w) =>
            {
                w.Open(Tag.Span);          // one part: the fact's line drops the space between parts
                w.ShortDate(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.Start, w.Context.Zone).DateTime)); w.Text(", "); w.Clock(slot.Start); w.Text("–"); w.Clock(slot.End);
                w.Close(Tag.Span);
            }));
        if (i.AreaName is { } area) rows.Add(new("items.col.area", new Text(area)));
        rows.Add(Fact("items.col.whose", (ref Html w) => ItemCells.WhoText(ref w, v)));
        if (i.Priority is 1 or 3) rows.Add(Fact("form.priority", (ref Html w) => w.T(i.Priority == 1 ? "form.priority.first" : "form.priority.last")));
        if (v.Labels is { Length: > 0 } labels)
            rows.Add(Fact("item.f.labels", (ref Html w) => { foreach (var l in labels) { w.Gap(); Badge.OfCategory(l.Name, l.Colour).Write(ref w); } }));
        if (i.Minutes is { } min) rows.Add(Fact("item.f.duration", (ref Html w) => w.T("lines.min", [("n", min)])));
        return [.. rows];
    }
}
