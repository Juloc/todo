using Base.Ui;
using Todo.Data;

namespace Todo.Components;

/// <summary>Which list of days the table is: they differ in the day column and in the widths.</summary>
internal enum TableKind { Today, Inbox, Upcoming }

/// <summary>The columns of Today as an explorer table (UI rule A11, C2): the tick and title, the kind in words, the area, who, the time, where it came from and the state. Written straight into the buffer, like the base's tables.</summary>
internal static class TodayTable
{
    public static Column<TodayRow>[] Columns(DateOnly today, DateOnly day, string next, RowLabels? labels = null, TableKind kind = TableKind.Today, bool times = false, bool first = false)
    {
        var from = "?from=" + Uri.EscapeDataString(next);      // a row opens the item's own page; the way back leads to this list (Back.Path checks it)
        var tags = labels ?? RowLabels.None;
        // Today's table stands beside the week (a narrow table): area and person share what is left there; on Inbox and Upcoming they have their width and the title gives way
        var fixedWidth = kind == TableKind.Today ? ColumnWidth.Auto : ColumnWidth.Narrow;
        var columns = new List<Column<TodayRow>>(6) { new("today.col.title", (ref Html h, TodayRow r) => Title(ref h, r, next, from, today, tags)) { Wrap = true } };
        // a day still to come has nothing to say about when; Upcoming's rows stand under their day, so there is no Due column; only the time of day (and, for what is late, how late)
        if (kind == TableKind.Today && day <= today) columns.Add(new("items.col.due", (ref Html h, TodayRow r) => { When(ref h, r, today, day); if (r.Done is null) ItemCells.First(ref h, r.Item); if (r.Done is null) ItemCells.Slot(ref h, tags.Slot(r.Item.Id), today); }) { PhoneHide = true, Width = ColumnWidth.Narrow, Wrap = true });
        else if (kind == TableKind.Upcoming && times) columns.Add(new("items.col.time", (ref Html h, TodayRow r) => { var slot = tags.Slot(r.Item.Id); var said = LateOrTime(ref h, r); if (!ItemCells.First(ref h, r.Item) && !said && slot is null) h.Text("–"); ItemCells.Slot(ref h, slot, today, r.Due < today ? today : r.Due); }) { PhoneHide = true, Width = ColumnWidth.Medium, Wrap = true });
        // the tag "Zuerst" stands beside the day; a list without a day column has a column for it, only while a row needs it
        else if (first) columns.Add(new("form.priority", static (ref Html h, TodayRow r) => { if (!ItemCells.First(ref h, r.Item)) h.Text("–"); }) { PhoneHide = true, Width = ColumnWidth.Narrow });
        if (kind != TableKind.Inbox) columns.Add(new("items.col.area", static (ref Html h, TodayRow r) => { if (r.Item.AreaName is { } a) h.Text(a); else h.Text("–"); }) { PhoneHide = true, Width = fixedWidth });
        columns.Add(new("items.col.whose", static (ref Html h, TodayRow r) => Who(ref h, r)) { PhoneHide = true, Width = fixedWidth });
        columns.Add(new("item.f.labels", (ref Html h, TodayRow r) => ItemColumns.Labels(ref h, r.Item, tags)) { PhoneHide = true, From = ColumnFrom.L, Width = ColumnWidth.Medium });
        // an open row whose person column says "in turn" does not say it again; a long project name breaks, it is never cut
        columns.Add(new("items.col.repeats", static (ref Html h, TodayRow r) => ItemColumns.Repeats(ref h, r.Item, sayTurn: r.Done is not null)) { PhoneHide = true, From = ColumnFrom.Xl, Wrap = true });
        return [.. columns];
    }

    /// <summary>Whether a row of the list has a high importance (<see cref="Columns"/> asks).</summary>
    public static bool AnyFirst(IEnumerable<TodayRow> rows) => rows.Any(static r => r.Item.Priority == 1);

    /// <summary>The base's tick cell: the ring (a post that leads back to <c>#item-&lt;id&gt;</c>; its tone is the priority) and the title as a link to the item, then the meta line of a phone (<see cref="RowMeta"/>); on a computer's wide table the cell is one line and the columns say it.</summary>
    private static void Title(ref Html h, TodayRow r, string next, string from, DateOnly today, RowLabels labels)
    {
        var item = r.Item;
        // a done row keeps its Bereich on a phone, in the page and in the row a tick swaps in (the rest of the meta line is about what is still to do)
        var parts = r.Done is null ? RowMeta.Parts(item, r.LateDays, r.ForName ?? item.AssigneeName, null, labels.For(item.Id), labels.Slot(item.Id))
            : item.AreaName is null ? [] : RowMeta.Parts(item, 0, null, null).Where(p => p.Kind == MetaKind.Area).ToList();
        var id = item.Id.ToString("D");
        new TickCell(item.Title, "/items/" + id + from, "/items/" + id + "/done", "row.tick")
        {
            Tone = TaskCell.Tone(item.Priority),
            Done = r.Done is not null,
            DoneAction = r.Done is { } done ? "/completions/" + done.Id.ToString("D") + "/remove" : null,
            DoneLabelKey = "row.untick",
            Fields = r.Done is null ? [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)] : [("next", next)],
            Meta = RowMeta.Ticks(h.Texts, h.Context.Zone, item, parts, today),
            AnchorId = TaskCell.Anchor(item.Id),
            SwapParts = Swaps.Days,
            Compact = true,
        }.Write(ref h);
    }

    /// <summary>Who: the person it is for (the name, "turn by turn" for a rotation), or "Household" / "Private"; a done row says who did it.</summary>
    private static void Who(ref Html h, TodayRow r)
    {
        var name = r.Done is { } d ? d.DoneByName : r.ForName ?? r.Item.AssigneeName;
        h.Open(Tag.Span); h.Class("who"u8);
        if (name is not null)
        {
            h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span);
            if (r.Done is null && r.Item.Rotates) { h.Open(Tag.Span); h.Class("muted"u8); h.T("today.rotates"); h.Close(Tag.Span); }
        }
        else h.T(Bits.Whose(r.Item.Household));
        h.Close(Tag.Span);
    }

    private static void When(ref Html h, TodayRow r, DateOnly today, DateOnly day)
    {
        if (r.Done is { } d) { if (d.Source == "tap") h.Clock(d.DoneAt); else h.T("row.entered"); return; }
        if (LateOrTime(ref h, r)) return;
        if (day != today) h.Text("–");          // another day: the heading says which day
        else h.T("item.today");
    }

    /// <summary>How late it is in red, else its time of day; false when it has neither.</summary>
    private static bool LateOrTime(ref Html h, TodayRow r)
    {
        if (r.LateDays > 0) { h.Open(Tag.Span); h.Class("late-text"u8); h.Plural("row.late", r.LateDays); h.Close(Tag.Span); return true; }
        if (r.Item.Time is not { } at) return false;
        h.Open(Tag.Span); h.Class("tm"u8); Bits.Time(ref h, at); h.Close(Tag.Span);
        return true;
    }

    /// <summary>One group of Today's table: its head is the name in the person's language (a text key; the late group's is marked) and the base's count (<c>TableGroup.Head</c>, decision 600).</summary>
    public static TableGroup<TodayRow> Group(string titleKey, TodayRow[] rows)
    {
        IComponent head = titleKey == "today.g.late" ? Badge.Danger(titleKey) : new El(Tag.Span, new T(titleKey));
        return new TableGroup<TodayRow>(titleKey, rows) { Head = head, Count = rows.Length };
    }

    /// <summary>The groups of Today as ONE table (late, due, done, for others), each a folding block with its head; the column heads show once.</summary>
    public static IComponent Groups(IReadOnlyList<TableGroup<TodayRow>> groups, DateOnly today, DateOnly day, string next, bool canWrite, RowLabels? labels = null) =>
        List(groups, Columns(today, day, next, labels, first: AnyFirst(groups.SelectMany(g => g.Rows))), "today.title", "today", canWrite, next, "today.empty.title");

    /// <summary>One table of the lists of days (Today, Demnächst): raised rows in groups, the row's icons on a computer and its menu.</summary>
    public static Table<TodayRow> List(IReadOnlyList<TableGroup<TodayRow>> groups, Column<TodayRow>[] columns, string labelKey, string key, bool canWrite, string next, string emptyKey) =>
        new(new TableGroups<TodayRow>(groups), columns, emptyKey)
        {
            LabelKey = labelKey,
            Explorer = true,
            Key = key,
            RowMenu = Menu(canWrite, next),
            Actions = Icons(canWrite, next),
        };

    /// <summary>The same table without groups (Eingang).</summary>
    public static Table<TodayRow> List(IReadOnlyList<TodayRow> rows, Column<TodayRow>[] columns, string labelKey, string key, bool canWrite, string next, string emptyKey) =>
        new(rows, columns, emptyKey)
        {
            LabelKey = labelKey,
            Explorer = true,
            Key = key,
            RowMenu = Menu(canWrite, next),
            Actions = Icons(canWrite, next),
        };

    private static TableMenu<TodayRow>? Menu(bool canWrite, string next) => RowDo.Menu<TodayRow>(static r => r.Item.Id, canWrite, next);
    private static Cell<TodayRow>? Icons(bool canWrite, string next) => canWrite ? (ref Html h, TodayRow r) => RowDo.Icons(ref h, r.Item.Id, r.Done is not null, next) : null;
}

/// <summary>The line under the title: the day in words, then how many are open and late ("Tue 8 Dec · 5 open, 2 late").</summary>
internal sealed class DayLine(DateOnly day, DateOnly today, int open, int late) : IComponent
{
    public void Write(ref Html h)
    {
        if (day == today) { h.ShortDate(day); h.Text(" · "); }          // another day's date is the page's title
        h.T("today.summary", [("open", open), ("late", late)]);
    }
}
