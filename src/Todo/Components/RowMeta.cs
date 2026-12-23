using Base.Ui;
using Todo.Data;

namespace Todo.Components;

/// <summary>What one part of a row's meta line says (docs/mockups/2026-12-11-daily-use-v3.html, ".m"): small icon and words, never a kind word and never "Haushalt".</summary>
internal enum MetaKind { Late, Day, Paused, First, Time, Planned, Rotates, Rule, Checklist, Step, Area, Private, For, Label }

/// <summary>One part of the meta line: the kind, a number or two (days late, "1 of 3"), a word (the area, the person, the project) and a day.</summary>
internal readonly record struct MetaPart(MetaKind Kind, int N = 0, int Of = 0, string? Text = null, DateOnly? Day = null, Rule? Rule = null, string? Icon = null, SlotSpan? Slot = null);

/// <summary>
/// The meta line under a row's title on a phone, as a list of parts so the rule is pure and testable (the tick cell takes them as <see cref="Ticks"/>): the late date in red, the day (on lists that mix days), "Zuerst" for a high importance (the red ring alone says it only in a colour), the time in the accent, how it comes back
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
        if (i.Paused) parts.Add(new MetaPart(MetaKind.Paused));
        if (i.Priority == 1) parts.Add(new MetaPart(MetaKind.First));
        if (i.Time is not null) parts.Add(new MetaPart(MetaKind.Time));
        if (slot is not null) parts.Add(new MetaPart(MetaKind.Planned, Slot: slot));
        if (i.StepOf > 0 && i.StepNo > 0) parts.Add(new MetaPart(MetaKind.Step, i.StepNo, i.StepOf, i.Under));
        else if (i.Holds == "checklist") parts.Add(new MetaPart(MetaKind.Checklist, i.LinesDone, i.LinesTotal));
        else if (i.Holds == "project") parts.Add(new MetaPart(MetaKind.Step, Math.Min(i.LinesDone + 1, i.LinesTotal), i.LinesTotal));
        else if (i.Rule is not null) parts.Add(i.Rotates ? new MetaPart(MetaKind.Rotates) : new MetaPart(MetaKind.Rule, Rule: i.Rule));
        if (i.AreaName is { } area) parts.Add(new MetaPart(MetaKind.Area, Text: area, Icon: i.AreaIcon));
        if (forName is not null) parts.Add(new MetaPart(MetaKind.For, Text: forName));
        else if (!i.Household) parts.Add(new MetaPart(MetaKind.Private));
        if (labels is not null) foreach (var l in labels.Take(MaxLabels)) parts.Add(new MetaPart(MetaKind.Label, N: l.Colour, Text: l.Name));
        return parts;
    }

    /// <summary>When the slot starts as a row says it: the time alone today, else the short day and the time (in the reader's zone).</summary>
    internal static string PlannedAt(FormatSpec format, TimeZoneInfo zone, SlotSpan slot, DateOnly today, DateOnly? beside = null)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.Start, zone).DateTime);
        Span<char> b = stackalloc char[Format.BufferSize];
        var at = new string(b[..Format.Clock(b, slot.Start, zone)]);
        return day == (beside ?? today) ? at : new string(b[..Format.ShortDate(b, day, today, format)]) + " " + at;
    }

    /// <summary>The parts as the meta line of the base's tick cell: one part each, a small icon first where the mockup has one; a label is the base's label badge.</summary>
    public static TickPart[] Ticks(TextSet texts, TimeZoneInfo zone, ItemRow i, List<MetaPart> parts, DateOnly today)
    {
        var ticks = new List<TickPart>(parts.Count + 1);
        Span<char> b = stackalloc char[Format.BufferSize];
        foreach (var p in parts)
        {
            switch (p.Kind)
            {
                case MetaKind.Late: ticks.Add(new(PlainText.Plural(texts, "row.late", p.N), Kind: TickPartKind.Late)); break;
                case MetaKind.Day: ticks.Add(new(p.Day == today ? PlainText.Of(texts, "item.today") : new string(b[..Format.ShortDate(b, p.Day!.Value, today, texts.Format)]))); break;
                case MetaKind.Paused: ticks.Add(new(PlainText.Of(texts, "item.paused"), Ic.Pause)); break;
                case MetaKind.First: ticks.Add(new(PlainText.Of(texts, "form.priority.first"), Ic.Flag)); break;
                case MetaKind.Time: ticks.Add(new(i.Time!.Value.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), Ic.Clock, TickPartKind.Accent)); break;
                case MetaKind.Planned: ticks.Add(new(PlainText.Of(texts, "row.planned") + " " + PlannedAt(texts.Format, zone, p.Slot!, today), Ic.Calendar)); break;
                case MetaKind.Rotates: ticks.Add(new(PlainText.Of(texts, "today.rotates"), Ic.Refresh)); break;
                case MetaKind.Rule: ticks.Add(new(Bits.RuleWords(texts, p.Rule), Ic.Refresh)); break;
                // one that holds nothing yet says what it is
                case MetaKind.Checklist when p.Of == 0: ticks.Add(new(PlainText.Of(texts, "kind.list"), Ic.List)); break;
                case MetaKind.Step when p.Of == 0: ticks.Add(new(PlainText.Of(texts, "kind.project"), Ic.Folder)); break;
                case MetaKind.Checklist: ticks.Add(new(PlainText.Of(texts, "kind.n_of", ("n", N(p.N)), ("of", N(p.Of))), Ic.List)); break;
                case MetaKind.Step:
                    var step = PlainText.Of(texts, "kind.step_of", ("n", N(p.N)), ("of", N(p.Of)));
                    ticks.Add(new(p.Text is { } project ? step + " · " + project : step, Ic.Folder));
                    break;
                case MetaKind.Area: ticks.Add(new(p.Text!, p.Icon is { } icon && IconSprite.Has(icon) ? icon : "home")); break;
                case MetaKind.Private: ticks.Add(new(PlainText.Of(texts, "row.mine"), Ic.Lock)); break;
                case MetaKind.Label: ticks.Add(new(p.Text!, Kind: TickPartKind.Label, Colour: p.N)); break;
                case MetaKind.For: ticks.Add(new(PlainText.Of(texts, "row.for", ("name", p.Text!)), Ic.User)); break;
            }
        }
        if (i.Google) ticks.Add(new("Google", Ic.Globe));
        return [.. ticks];
    }

    private static string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
