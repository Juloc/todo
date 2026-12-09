using Base.Ui;
using Todo.Data;

namespace Todo.Components;

// STOPGAP for the base (CODE-07): the base's Table has groups whose title is a plain string, so an app cannot give a group a title that is a text key (language). Today therefore writes ONE Table per group (late,
// due, done, for others) inside one card; the later tables hide their header row and share the columns' widths (app.css, ".today-groups"), so the group heads are text keys. Told to the base chief chat: TableGroup wants a TitleKey.

/// <summary>The columns of Today as an explorer table (UI rule A10, C2): the tick and title, the kind in words, the area, who, the time, where it came from and the state. Written straight into the buffer, like the base's tables.</summary>
internal static class TodayTable
{
    public static Column<TodayRow>[] Columns(DateOnly today, DateOnly day, string next) =>
    [
        new("today.col.title", (ref Html h, TodayRow r) => Title(ref h, r, next)) { Wrap = true },
        new("today.col.kind", static (ref Html h, TodayRow r) => Kind(ref h, r)) { PhoneHide = true },
        new("items.col.area", static (ref Html h, TodayRow r) => { if (r.Item.AreaName is { } a) h.Text(a); else h.Text("–"); }) { From = ColumnFrom.L, PhoneHide = true },
        new("items.col.whose", static (ref Html h, TodayRow r) => Who(ref h, r)) { PhoneHide = true },
        new("today.col.time", (ref Html h, TodayRow r) => When(ref h, r, today, day)) { PhoneHide = true },
        new("today.col.origin", static (ref Html h, TodayRow r) => Origin(ref h, r)) { From = ColumnFrom.L, PhoneHide = true },
        new("items.col.state", (ref Html h, TodayRow r) => State(ref h, r, today)) { PhoneHide = true },
    ];

    /// <summary>The tick (the base's <c>TickButton</c>: a post that leads back to <c>#item-&lt;id&gt;</c>) and the title as a link to the item; a project's step shows its project after the title.</summary>
    private static void Title(ref Html h, TodayRow r, string next)
    {
        var item = r.Item;
        h.Open(Tag.Span); h.Class("tick-cell"u8);
        Bits.RowId(ref h, item.Id);
        (string Name, string Value)[] title = [("title", item.Title)];
        if (r.Done is { } done) TickButton.Write(ref h, "", true, "row.untick", "/completions/" + done.Id.ToString("D") + "/remove", title, [("next", next)]);
        else TickButton.Write(ref h, "/items/" + item.Id.ToString("D") + "/done", false, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)]);
        h.Open(Tag.A); h.Class("tick-main"u8); h.SetUrl(Attr.Href, "/items/", item.Id);
        h.Open(Tag.Span); h.Class("tick-title"u8); if (r.Done is not null) h.Class("done"u8); h.Text(item.Title); h.Close(Tag.Span);
        if (item.Under is { } project) { h.Open(Tag.Span); h.Class("tick-under"u8); h.Text(" · "); h.Text(project); h.Close(Tag.Span); }
        Sub(ref h, r);
        h.Close(Tag.A);
        // below the width where the origin has a column of its own, its mark stands after the title (app.css hides this one where the column shows)
        if (item.Google) { h.Open(Tag.Span); h.Class("tick-origin"u8); Origin(ref h, r); h.Close(Tag.Span); }
        h.Close(Tag.Span);
    }

    /// <summary>
    /// The second line of a phone row (C7: two lines per item): the kind in words, the time, how it comes back or how late it is, the area, household or mine and whose turn it is. Written into the title's cell and shown only on a phone
    /// (app.css); on a computer the same facts are columns of their own, so a phone's line is one line of words and not a squeezed row of cells.
    /// </summary>
    private static void Sub(ref Html h, TodayRow r)
    {
        var i = r.Item;
        h.Open(Tag.Span); h.Class("tick-sub"u8);
        h.T(KindKey(i));
        if (r.Done is { } d)
        {
            h.Text(" · "); if (d.DoneByName is { } by) h.T("row.done_by", "name", by); else h.T("row.done_gone");
            if (d.Source == "tap") { h.Text(" · "); h.Clock(d.DoneAt); }
        }
        else
        {
            if (i.Time is { } at) { h.Text(" · "); Bits.Time(ref h, at); }
            if (r.LateDays > 0) { h.Text(" · "); h.Open(Tag.Span); h.Class("late-text"u8); h.Plural("row.late", r.LateDays); h.Close(Tag.Span); }
            else if (i.StepOf > 0 && i.StepNo > 0) { h.Text(" · "); h.T("kind.step_of", [("n", i.StepNo), ("of", i.StepOf)]); if (i.Under is { } project) { h.Text(" · "); h.Text(project); } }
            else if (i.Holds == "checklist" && i.LinesTotal > 0) { h.Text(" · "); h.Number(i.LinesDone); h.Text("/"); h.Number(i.LinesTotal); }
            else if (i.Rule is not null) { h.Text(" · "); Bits.Rule(ref h, i.Rule); }
            if (i.AreaName is { } area) { h.Text(" · "); h.Text(area); }
            h.Text(" · "); h.T(Bits.Whose(i.Household));
            if (r.ForName is { } who) { h.Text(" · "); h.T("row.for", "name", who); if (i.Rotates) { h.Text(" · "); h.T("today.rotates"); } }
        }
        h.Close(Tag.Span);
    }

    private static string KindKey(ItemRow i) => i.Holds == "checklist" ? "kind.list" : i.Holds == "project" || i.StepOf > 0 ? "kind.project" : i.Rule is not null ? "kind.chore" : "kind.task";

    /// <summary>The kind in words: task, chore (with its rhythm), checklist (with "3/7"), project (with "step 2 of 5"). Words and an icon, never an icon alone (C2).</summary>
    private static void Kind(ref Html h, TodayRow r)
    {
        var i = r.Item;
        var key = KindKey(i);
        var icon = key switch { "kind.list" => "list", "kind.project" => "folder", "kind.chore" => "refresh", _ => "check-circle" };
        h.Open(Tag.Span); h.Class("badge"u8); h.Class("no"u8); h.Class("fixed"u8);
        Icon.Write(ref h, icon);
        h.T(key);
        h.Close(Tag.Span);
        if (r.Done is not null && i.StepOf == 0) return;
        h.Open(Tag.Span); h.Class("kind-detail"u8);
        if (i.Holds == "checklist" && i.LinesTotal > 0) { h.Number(i.LinesDone); h.Text("/"); h.Number(i.LinesTotal); }
        else if (i.StepOf > 0 && i.StepNo > 0) h.T("kind.step_of", [("n", i.StepNo), ("of", i.StepOf)]);
        else if (i.Rule is not null && r.Done is null) Bits.Rule(ref h, i.Rule);
        h.Close(Tag.Span);
    }

    /// <summary>Who: the person it is for (a round mark with the initial and the name, "turn by turn" for a rotation), or the household or the caller; a done row says who did it.</summary>
    private static void Who(ref Html h, TodayRow r)
    {
        var name = r.Done is { } d ? d.DoneByName : r.ForName;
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
        if (r.Item.Time is { } at) Bits.Time(ref h, at);
        else if (day != today) h.ShortDate(day);
        else h.Text("–");
    }

    /// <summary>Where an item comes from: the mark of a linked Google list (a mark in words, C2). Todo keeps no record of a calendar block yet, so no calendar chip is written (docs/DECISIONS.md).</summary>
    private static void Origin(ref Html h, TodayRow r)
    {
        if (!r.Item.Google) { h.Text("–"); return; }
        h.Open(Tag.Span); h.Class("badge"u8); h.Class("no"u8); Icon.Write(ref h, Ic.Globe); h.Text("Google"); h.Close(Tag.Span);
    }

    private static void State(ref Html h, TodayRow r, DateOnly today)
    {
        if (r.Done is not null) StateTag.Write(ref h, "ok", "today.state.done", icon: Ic.CheckCircle);
        else if (r.LateDays > 0) StateTag.Write(ref h, "blocked", "items.state.late", icon: Ic.Alert);
        else if (r.Due <= today) StateTag.Write(ref h, "waiting", "today.state.today", icon: Ic.Clock);
        else StateTag.Write(ref h, "ok", "items.state.planned", icon: Ic.Clock);
    }

    /// <summary>One group: its head (the name and the count) and its table. Only the first table shows its column heads (<paramref name="first"/>).</summary>
    public static IComponent Group(string titleKey, TodayRow[] rows, DateOnly today, DateOnly day, string next, Guid? openId, bool first) =>
        new El(Tag.Section,
            new El(Tag.Div, new El(Tag.Span, new T(titleKey)), new El(Tag.Span, new Text(rows.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))).Class("count")).Class("today-group-head"),
            new Table<TodayRow>(rows, Columns(today, day, next), "today.empty.title")
            {
                LabelKey = titleKey,
                Explorer = true,
                Key = "today",
                Panel = new TablePanel<TodayRow>("/items/", "/panel", static r => r.Item.Id) { IsOpen = r => r.Item.Id == openId },
            }).Class("today-group").Class(first ? "first" : "later");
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
