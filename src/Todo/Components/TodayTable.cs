using Base.Ui;
using Todo.Data;

namespace Todo.Components;

// STOPGAP for the base (CODE-07): the base's Table has groups whose title is a plain string, so an app cannot give a group a title that is a text key (language). Today therefore writes ONE Table per group (late,
// due, done, for others) inside one card; the later tables hide their header row and share the columns' widths (app.css, ".today-groups"), so the group heads are text keys. Told to the base chief chat: TableGroup wants a TitleKey.

/// <summary>The columns of Today as an explorer table (UI rule A11, C2): the tick and title, the kind in words, the area, who, the time, where it came from and the state. Written straight into the buffer, like the base's tables.</summary>
internal static class TodayTable
{
    public static Column<TodayRow>[] Columns(DateOnly today, DateOnly day, string next, RowLabels? labels = null)
    {
        var from = "?from=" + Uri.EscapeDataString(next);      // a row opens the item's own page; the way back leads to this list (Back.Path checks it)
        return Columns(today, day, next, from, labels);
    }

    private static Column<TodayRow>[] Columns(DateOnly today, DateOnly day, string next, string from, RowLabels? labels) =>
    [
        new("today.col.title", (ref Html h, TodayRow r) => Title(ref h, r, next, from, today, labels ?? RowLabels.None)) { Wrap = true },
        new("items.col.due", (ref Html h, TodayRow r) => When(ref h, r, today, day)) { PhoneHide = true },
        new("items.col.area", static (ref Html h, TodayRow r) => { if (r.Item.AreaName is { } a) h.Text(a); else h.Text("–"); }) { PhoneHide = true },
        new("items.col.whose", static (ref Html h, TodayRow r) => Who(ref h, r)) { PhoneHide = true },
    ];

    /// <summary>The ring (the base's <c>TickButton</c>: a post that leads back to <c>#item-&lt;id&gt;</c>; its colour is the priority, app.css) and the title as a link to the item, then the meta line of a phone (<see cref="RowMeta"/>); on a wide screen the same facts are the columns.</summary>
    private static void Title(ref Html h, TodayRow r, string next, string from, DateOnly today, RowLabels labels)
    {
        var item = r.Item;
        h.Open(Tag.Span); h.Class("tick-cell"u8); h.Class(Priority(item.Priority));
        Bits.RowId(ref h, item.Id);
        (string Name, string Value)[] title = [("title", item.Title)];
        if (r.Done is { } done) TickButton.Write(ref h, "", true, "row.untick", "/completions/" + done.Id.ToString("D") + "/remove", title, [("next", next)]);
        else TickButton.Write(ref h, "/items/" + item.Id.ToString("D") + "/done", false, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)]);
        h.Open(Tag.A); h.Class("tick-main"u8); h.SetUrl(Attr.Href, "/items/", item.Id, from);
        h.Open(Tag.Span); h.Class("tick-title"u8); if (r.Done is not null) h.Class("done"u8); h.Text(item.Title); h.Close(Tag.Span);
        if (item.Rule is not null && r.Done is null) { h.Open(Tag.Span); h.Class("tick-rule"u8); Icon.Write(ref h, Ic.Refresh); h.Close(Tag.Span); }
        if (item.Under is { } project) { h.Open(Tag.Span); h.Class("tick-under"u8); h.Text(" · "); h.Text(project); h.Close(Tag.Span); }
        if (r.Done is null) labels.WriteChips(ref h, item.Id);
        if (r.Done is null) RowMeta.Write(ref h, item, RowMeta.Parts(item, r.LateDays, r.ForName ?? item.AssigneeName, null, labels.For(item.Id)), today);
        else if (item.AreaName is not null) RowMeta.Write(ref h, item, RowMeta.Parts(item, 0, null, null).Where(p => p.Kind == MetaKind.Area).ToList(), today);      // a done row keeps its Bereich on a phone, in the page and in the row a tick swaps in (the rest of the meta line is about what is still to do)
        h.Close(Tag.A);
        if (item.Google) { h.Open(Tag.Span); h.Class("tick-origin"u8); Origin(ref h, r); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }

    /// <summary>The ring's priority class: 1 danger, 2 plain, 3 accent (the three levels of the calendar door, docs/PLAN-daily-use.md).</summary>
    internal static string Priority(int priority) => priority switch { 1 => "p1", 3 => "p3", _ => "p2" };

    /// <summary>Who: the person it is for (a round mark with the initial and the name, "turn by turn" for a rotation), or "Household" / "Private"; a done row says who did it.</summary>
    private static void Who(ref Html h, TodayRow r)
    {
        var name = r.Done is { } d ? d.DoneByName : r.ForName ?? r.Item.AssigneeName;
        h.Open(Tag.Span); h.Class("who"u8);
        if (name is not null)
        {
            new Avatar(name).Write(ref h);
            h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span);
            if (r.Done is null && r.Item.Rotates) { h.Open(Tag.Span); h.Class("muted"u8); h.T("today.rotates"); h.Close(Tag.Span); }
        }
        else h.T(Bits.Whose(r.Item.Household));
        h.Close(Tag.Span);
    }

    private static void When(ref Html h, TodayRow r, DateOnly today, DateOnly day)
    {
        if (r.Done is { } d) { if (d.Source == "tap") h.Clock(d.DoneAt); else h.T("row.entered"); return; }
        if (r.LateDays > 0) { h.Open(Tag.Span); h.Class("late-text"u8); h.Plural("row.late", r.LateDays); h.Close(Tag.Span); return; }
        if (r.Item.Time is { } at) { h.Open(Tag.Span); h.Class("tm"u8); Bits.Time(ref h, at); h.Close(Tag.Span); }
        else if (r.Due == DateOnly.MaxValue) h.Text("–");          // Eingang: an item without a day
        else if (day != today) h.Text("–");          // Upcoming and another day: the heading says which day
        else h.T("item.today");
    }

    /// <summary>Where an item comes from: the mark of a linked Google list (a mark in words, C2). Todo keeps no record of a calendar block yet, so no calendar chip is written (docs/DECISIONS.md).</summary>
    private static void Origin(ref Html h, TodayRow r)
    {
        if (!r.Item.Google) { h.Text("–"); return; }
        h.Open(Tag.Span); h.Class("badge"u8); h.Class("no"u8); Icon.Write(ref h, Ic.Globe); h.Text("Google"); h.Close(Tag.Span);
    }

    /// <summary>One group: its head (the name and the count) and its table. Only the first table shows its column heads (<paramref name="first"/>).</summary>
    public static IComponent Group(string titleKey, TodayRow[] rows, DateOnly today, DateOnly day, string next, bool first, RowLabels? labels = null) =>
        new El(Tag.Section,
            new El(Tag.Div, new El(Tag.Span, new T(titleKey)), new El(Tag.Span, new Text(rows.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))).Class("count")).Class("today-group-head"),
            new Table<TodayRow>(rows, Columns(today, day, next, labels), "today.empty.title")
            {
                LabelKey = titleKey,
                Explorer = true,
                Key = "today",
            }).Class("today-group").Class(first ? "first" : "later").Class(titleKey == "today.g.late" ? "late" : "plain");
}

/// <summary>The line under the title: the day in words, then how many are open and late ("Tue 8 Dec · 5 open, 2 late").</summary>
internal sealed class DayLine(DateOnly day, int open, int late) : IComponent
{
    public void Write(ref Html h)
    {
        h.ShortDate(day);
        h.Text(" · ");
        h.T("today.summary", [("open", open), ("late", late)]);
    }
}
