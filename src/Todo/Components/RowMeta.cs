using Base.Ui;
using Todo.Data;

namespace Todo.Components;

/// <summary>What one part of a row's meta line says (docs/mockups/2026-12-11-daily-use-v3.html, ".m"): small icon and words, never a kind word and never "Haushalt".</summary>
internal enum MetaKind { Late, Day, Time, Planned, Rotates, Rule, Checklist, Step, Area, Private, For, Label }

/// <summary>One part of the meta line: the kind, a number or two (days late, "1 of 3"), a word (the area, the person, the project) and a day.</summary>
internal readonly record struct MetaPart(MetaKind Kind, int N = 0, int Of = 0, string? Text = null, DateOnly? Day = null, Rule? Rule = null, string? Icon = null, SlotSpan? Slot = null);

/// <summary>
/// The meta line under a row's title on a phone, as a list of parts so the rule is pure and testable (the writer is <see cref="Write"/>): the late date in red, the day (on lists that mix days), the time in the accent, how it comes back
/// (or "reihum"), a checklist's "1 of 3" or a project's step, the area, and "Privat" or "für sam". A household item that is nobody's in particular says nothing about it.
/// </summary>
internal static class RowMeta
{
    /// <summary>At most this many labels stand in a meta line; the item page has them all.</summary>
    public const int MaxLabels = 3;

    /// <param name="lateDays">How many days it is late (0: not late).</param>
    /// <param name="forName">Whose turn or who it is given to; null for nobody in particular.</param>
    /// <param name="day">A day to name when the list mixes days (All); null on Today, where every row is that day.</param>
    public static List<MetaPart> Parts(ItemRow i, int lateDays, string? forName, DateOnly? day = null, ItemLabel[]? labels = null, SlotSpan? slot = null)
    {
        var parts = new List<MetaPart>(6);
        if (lateDays > 0) parts.Add(new MetaPart(MetaKind.Late, lateDays));
        else if (day is { } d) parts.Add(new MetaPart(MetaKind.Day, Day: d));
        if (i.Time is not null) parts.Add(new MetaPart(MetaKind.Time));
        if (slot is not null) parts.Add(new MetaPart(MetaKind.Planned, Slot: slot));
        if (i.StepOf > 0 && i.StepNo > 0) parts.Add(new MetaPart(MetaKind.Step, i.StepNo, i.StepOf, i.Under));
        else if (i.Holds == "checklist" && i.LinesTotal > 0) parts.Add(new MetaPart(MetaKind.Checklist, i.LinesDone, i.LinesTotal));
        else if (i.Rule is not null) parts.Add(i.Rotates ? new MetaPart(MetaKind.Rotates) : new MetaPart(MetaKind.Rule, Rule: i.Rule));
        if (i.AreaName is { } area) parts.Add(new MetaPart(MetaKind.Area, Text: area, Icon: i.AreaIcon));
        if (forName is not null) parts.Add(new MetaPart(MetaKind.For, Text: forName));
        else if (!i.Household) parts.Add(new MetaPart(MetaKind.Private));
        if (labels is not null) foreach (var l in labels.Take(MaxLabels)) parts.Add(new MetaPart(MetaKind.Label, N: l.Colour, Text: l.Name));
        return parts;
    }

    /// <summary>When the slot starts as a row says it: the time alone today, else the short day and the time (in the reader's zone).</summary>
    public static void PlannedAt(ref Html h, SlotSpan slot, DateOnly today)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.Start, h.Context.Zone).DateTime);
        if (day != today) { h.ShortDate(day); h.Text(" "); }
        h.Clock(slot.Start);
    }

    /// <summary>The parts as the markup of <c>.tick-sub</c>: one span per part, a small icon first where the mockup has one.</summary>
    public static void Write(ref Html h, ItemRow i, List<MetaPart> parts, DateOnly today)
    {
        h.Open(Tag.Span); h.Class("tick-sub"u8);
        foreach (var p in parts)
        {
            h.Open(Tag.Span);
            switch (p.Kind)
            {
                case MetaKind.Late: h.Class("late-text"u8); h.Plural("row.late", p.N); break;
                case MetaKind.Day: if (p.Day == today) h.T("item.today"); else h.ShortDate(p.Day!.Value); break;
                case MetaKind.Time: h.Class("tm"u8); Icon.Write(ref h, Ic.Clock); Bits.Time(ref h, i.Time!.Value); break;
                case MetaKind.Planned: Icon.Write(ref h, Ic.Calendar); h.T("row.planned"); h.Text(" "); PlannedAt(ref h, p.Slot!, today); break;
                case MetaKind.Rotates: Icon.Write(ref h, Ic.Refresh); h.T("today.rotates"); break;
                case MetaKind.Rule: Icon.Write(ref h, Ic.Refresh); Bits.Rule(ref h, p.Rule); break;
                case MetaKind.Checklist: Icon.Write(ref h, Ic.List); h.T("kind.n_of", [("n", p.N), ("of", p.Of)]); break;
                case MetaKind.Step: Icon.Write(ref h, Ic.Folder); h.T("kind.step_of", [("n", p.N), ("of", p.Of)]); if (p.Text is { } project) { h.Text(" · "); h.Text(project); } break;
                case MetaKind.Area: Icon.Write(ref h, p.Icon is { } icon && IconSprite.Has(icon) ? icon : "home"); h.Text(p.Text!); break;
                case MetaKind.Private: Icon.Write(ref h, Ic.Lock); h.T("row.mine"); break;
                case MetaKind.Label: h.Open(Tag.Span); h.Class("cat-dot"u8); h.Class(RowLabels.Cat(p.N)); h.Close(Tag.Span); h.Text(p.Text!); break;
                case MetaKind.For: Icon.Write(ref h, Ic.User); h.T("row.for", "name", p.Text!); break;
            }
            h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
    }
}
