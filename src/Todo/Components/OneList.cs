using System.Globalization;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Pages;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The one list: older, today, the coming days, without a day; beside it on a computer the areas. The rows are the base's <see cref="TaskRow"/> with the area (its mark) under the title, the person when it is not the reader and the star.
/// Nothing stands twice: every open row falls into exactly one of the four parts (<see cref="Split"/>).
/// </summary>
internal sealed class OneList : IComponent
{
    public required BoardView Board { get; init; }
    public required Guid Me { get; init; }
    public bool CanWrite { get; init; }
    public Guid[] Persons { get; init; } = [];
    public Guid[] Areas { get; init; } = [];
    public Guid[] Labels { get; init; } = [];
    public string Query { get; init; } = "";
    public bool Important { get; init; }
    public bool Inbox { get; init; }
    public bool OlderShown { get; init; }
    public HashSet<string> More { get; init; } = [];
    public TidyState Tidy { get; init; } = new(null, 0, 0, 0, 0);

    public bool Filtered => Query.Length > 0 || Persons.Length > 0 || Areas.Length > 0 || Labels.Length > 0 || Important || Inbox;

    public List<(string Name, string Value)> Parts()
    {
        var parts = new List<(string, string)>();
        if (Query.Length > 0) parts.Add(("q", Query));
        if (Inbox) parts.Add(("show", "inbox"));
        if (Important) parts.Add(("important", "1"));
        foreach (var p in Persons) parts.Add(("person", p.ToString("D")));
        foreach (var a in Areas) parts.Add(("area", a.ToString("D")));
        foreach (var l in Labels) parts.Add(("label", l.ToString("D")));
        return parts;
    }

    public static string Address(IEnumerable<(string Name, string Value)> parts)
    {
        var query = string.Join('&', parts.Select(p => p.Name + "=" + Uri.EscapeDataString(p.Value)));
        return query.Length == 0 ? "/" : "/?" + query;
    }

    public string Here => Address(Parts());

    /// <summary>The address with this filter switched on, or off when it is on.</summary>
    public string Toggle(string name, string value)
    {
        var parts = Parts();
        if (!parts.Remove((name, value))) parts.Add((name, value));
        return Address(parts);
    }

    /// <summary>The colour an area is shown in: its own, else one from its place in the order.</summary>
    public static int Color(BoardArea[] areas, int at) => at < 0 ? 0 : areas[at].Color ?? at % 10;

    private bool Passes(BoardRow r) =>
        (Persons.Length == 0 || Persons.Contains(r.ForId ?? Guid.Empty)) && (Areas.Length == 0 || (r.AreaId is { } a && Areas.Contains(a)))
        && (!Important || r.Item.Priority == 1) && (!Inbox || IsInbox(r));

    private static bool IsInbox(BoardRow r) => r.Done is null && r.Due is null && r.AreaId is null && r.Item.Rule is null && !r.Item.Paused && r.Item.StepOf == 0;

    /// <summary>The order in the list: the day, then the important ones, then as in every list.</summary>
    public static int Order(BoardRow a, BoardRow b)
    {
        var d = (a.Due ?? DateOnly.MaxValue).CompareTo(b.Due ?? DateOnly.MaxValue);
        if (d != 0) return d;
        d = (a.Item.Priority != 1).CompareTo(b.Item.Priority != 1);
        return d != 0 ? d : BoardRow.Compare(a, b);
    }

    public sealed record Sections(BoardRow[] Older, BoardRow[] Today, BoardRow[] Done, BoardRow[] Later, BoardRow[] NoDay);

    public static Sections Split(IEnumerable<BoardRow> rows, DateOnly today)
    {
        List<BoardRow> older = [], now = [], done = [], later = [], none = [];
        foreach (var r in rows)
            (r.Done is not null ? done : r.Due is not { } due ? none : due < today ? older : due == today ? now : later).Add(r);
        older.Sort(Order); now.Sort(Order); later.Sort(Order); none.Sort(Order);
        done.Reverse();      // read with the newest first: the newest stands next to what is open
        return new([.. older], [.. now], [.. done], [.. later], [.. none]);
    }

    public void Write(ref Html h)
    {
        h.Use("c/TaskSheet.js");
        var s = Split(Board.Rows.Where(Passes), Board.Today);
        h.Open(Tag.Div); h.Class("al-grid"u8); if (Filtered) h.Class("al-chosen"u8);
        Side(ref h);
        h.Open(Tag.Div); h.Class("al-main"u8);
        if (Board.Counts.Inbox > 0 && !Filtered)
            new El(Tag.A, new Icon(Ic.Inbox), new Say("list.unsorted", ("n", N(Board.Counts.Inbox)))).Class("al-inbox").Set(Attr.Href, "/?show=inbox").Write(ref h);

        if (s.Older.Length > 0)
        {
            h.Open(Tag.Section); h.Class("al-older"u8); if (OlderShown || Filtered || More.Contains("older")) h.Class("al-shown"u8); h.Set(Attr.Id, "older");
            Head(ref h, new T("list.older"), null, s.Older.Length);
            var shown = More.Contains("older") || s.Older.Length <= TodayPage.Stretch ? s.Older : s.Older[^TodayPage.Stretch..];
            if (shown.Length < s.Older.Length) MoreLink(ref h, "older", s.Older.Length - shown.Length);
            Rows(ref h, shown, date: true);
            h.Close(Tag.Section);
            var parts = Parts(); parts.Add(("older", "1"));
            if (!Filtered) new El(Tag.A, new Icon(Ic.Up), new Say("list.older_line", ("n", N(s.Older.Length)))).Class("al-line").Set(Attr.Href, Address(parts) + "#older").Write(ref h);
        }
        if (CanWrite && !Filtered && Tidy.Run is not null) new El(Tag.Ul, new TidyRow(Tidy, Here)).Class("al-rows").Write(ref h);

        // a choice shows only the parts that have something in it: no empty day above the one task that has none
        if (Filtered && s.Older.Length + s.Today.Length + s.Done.Length + s.Later.Length + s.NoDay.Length == 0)
            new EmptyState(Ic.CheckCircle, Query.Length > 0 ? "list.none" : "list.empty_here") { Compact = true }.Write(ref h);
        h.Open(Tag.Section); h.Class("al-today"u8); h.Set(Attr.Id, "today");
        if (!Filtered || s.Today.Length + s.Done.Length > 0)
        {
            Head(ref h, new T("fmt.today"), new DayText(Board.Today, weekday: false), null);
            // one list a day: what is done stands above what is open, as what is past stands above what comes (the owner, 27 Dec)
            Rows(ref h, [.. s.Done, .. s.Today], date: false);
            if (s.Today.Length == 0) new El(Tag.P, new T("list.today_empty")).Class("muted").Write(ref h);
            if (CanWrite && !Filtered) new LinkButton("/tidy?fits=1&from=" + Uri.EscapeDataString(Here), "list.what_fits", ButtonKind.Tonal) { IconName = Ic.Spark, Wide = true, Dialog = true }.Write(ref h);
        }
        h.Close(Tag.Section);

        h.Open(Tag.Section); h.Class("al-later"u8); h.Set(Attr.Id, "later");
        var later = More.Contains("later") || s.Later.Length <= TodayPage.Stretch ? s.Later : s.Later[..TodayPage.Stretch];
        foreach (var day in later.GroupBy(r => r.Due!.Value))
        {
            var n = day.Key.DayNumber - Board.Today.DayNumber;
            IComponent title = n == 1 ? new T("fmt.tomorrow") : n < 7 ? new T(Weekday(day.Key)) : new DayText(day.Key, weekday: false);
            Head(ref h, title, n == 1 ? new T(Weekday(day.Key)) : n < 7 ? new DayText(day.Key, weekday: false) : null, null);
            Rows(ref h, [.. day], date: false);
        }
        if (later.Length < s.Later.Length) MoreLink(ref h, "later", s.Later.Length - later.Length);
        h.Close(Tag.Section);
        h.Close(Tag.Div);

        if (s.NoDay.Length > 0)
        {
            h.Open(Tag.Details); h.Class("al-noday"u8); h.Set(Attr.Id, "noday"); if (Filtered || More.Contains("noday")) h.Flag(Attr.Open);
            h.Open(Tag.Summary); new T("board.noday").Write(ref h); h.Open(Tag.Span); h.Class("al-n"u8); h.Text(N(s.NoDay.Length)); h.Close(Tag.Span); h.Close(Tag.Summary);
            var none = More.Contains("noday") || s.NoDay.Length <= TodayPage.Stretch ? s.NoDay : s.NoDay[..TodayPage.Stretch];
            Rows(ref h, none, date: false);
            if (none.Length < s.NoDay.Length) MoreLink(ref h, "noday", s.NoDay.Length - none.Length);
            h.Close(Tag.Details);
        }
        h.Close(Tag.Div);
    }

    /// <summary>The areas beside the list on a computer: mark, name, how many are open; a press filters.</summary>
    private void Side(ref Html h)
    {
        var open = Board.Rows.Where(r => r.Done is null && r.AreaId is not null).GroupBy(r => r.AreaId!.Value).ToDictionary(g => g.Key, g => g.Count());
        h.Open(Tag.Nav); h.Class("al-side"u8); h.AttrT(Attr.AriaLabel, "nav.areas");
        for (var k = 0; k < Board.Areas.Length; k++)
        {
            var a = Board.Areas[k];
            var on = Areas.Contains(a.Id);
            if (a.Resting && !on) continue;
            var link = new El(Tag.A, new AreaMark(a.Icon, Color(Board.Areas, k)), new El(Tag.Span, new Text(a.Name)).Class("al-name"),
                new El(Tag.Span, new Text(N(open.GetValueOrDefault(a.Id)))).Class("al-n")).Set(Attr.Href, Toggle("area", a.Id.ToString("D")));
            if (on) link.Class("on").Set(Attr.AriaCurrent, "true");
            link.Write(ref h);
        }
        h.Close(Tag.Nav);
    }

    private static void Head(ref Html h, IComponent title, IComponent? sub, int? count)
    {
        h.Open(Tag.H2); h.Class("al-head"u8);
        title.Write(ref h);
        if (sub is not null) { h.Open(Tag.Small); sub.Write(ref h); h.Close(Tag.Small); }
        if (count is { } n) { h.Open(Tag.Small); h.Text(N(n)); h.Close(Tag.Small); }
        h.Close(Tag.H2);
    }

    private void MoreLink(ref Html h, string what, int left)
    {
        var parts = Parts(); parts.Add(("more", what));
        new El(Tag.A, new Say("list.more", ("n", N(left)))).Class("al-line").Set(Attr.Href, Address(parts) + "#" + what).Write(ref h);
    }

    private void Rows(ref Html h, BoardRow[] rows, bool date)
    {
        if (rows.Length == 0) return;
        h.Open(Tag.Ul); h.Class("al-rows"u8);
        foreach (var r in rows) Row(ref h, r, date);
        h.Close(Tag.Ul);
    }

    private void Row(ref Html h, BoardRow r, bool date)
    {
        var item = r.Item;
        var done = r.Done is not null;
        var id = item.Id.ToString("D");
        var mark = done ? (CanWrite ? null : Ic.CheckCircle) : item.Paused ? Ic.Clock : item.Holds == "project" ? Ic.Folder : CanWrite ? null : Ic.CheckCircle;
        var cell = new TickCell(item.Title, "/items/" + id + "/window?from=" + Uri.EscapeDataString(Here), "/items/" + id + "/done", "row.tick")
        {
            Done = done,
            DoneAction = r.Done is { } c ? "/completions/" + c.Id.ToString("D") + "/remove" : null,
            DoneLabelKey = "row.untick",
            Fields = done ? [("next", Here)] : [("cid", Guid.CreateVersion7().ToString("D")), ("next", Here)],
            Meta = Meta(h.Texts, h.Context.Zone, r, date),
            AnchorId = done && Board.Rows.Any(o => o.Done is null && o.Item.Id == item.Id) ? "done-" + r.Done!.Id.ToString("D") : TaskCell.Anchor(item.Id),
            SwapParts = Swaps.Board,
            Mark = mark,
            Dialog = true,
        };
        List<IComponent> end = [];
        if (r.ForId is { } who && who != Me)
        {
            var name = r.ForName ?? Array.Find(Board.People, p => p.Id == who)?.Name ?? "";
            end.Add(new Avatar(name) { Size = AvatarSize.Small, Cat = Tone(Board.People, who), Label = name });
        }
        if (CanWrite && !done && item.StepOf == 0)
        {
            var on = item.Priority == 1;
            end.Add(new El(Tag.Div, new Form("/items/" + id + "/star", new HiddenField("on", on ? "0" : "1"), new HiddenField("next", Here),
                new Button(on ? "list.unstar" : "list.star", ButtonKind.Quiet) { IconName = "star", IconOnly = true }) { SwapParts = Swaps.Board, Layout = "line" }).Class(on ? "al-star on" : "al-star"));
        }
        new TaskRow(cell, end.Count == 0 ? null : new El(Tag.Span, [.. end]).Class("al-end")).Write(ref h);
    }

    private static int Tone(PersonRow[] people, Guid who)
    {
        ReadOnlySpan<int> tones = [1, 3, 6, 5, 0, 4, 2, 8, 7, 9];
        var at = Array.FindIndex(people, p => p.Id == who);
        return at < 0 ? 0 : tones[at % tones.Length];
    }

    private TickPart[] Meta(TextSet texts, TimeZoneInfo zone, BoardRow r, bool date)
    {
        var item = r.Item;
        var parts = new List<TickPart>(6);
        var at = Array.FindIndex(Board.Areas, a => a.Id == r.AreaId);
        if (at >= 0) parts.Add(new(Board.Areas[at].Name, Board.Areas[at].Icon, TickPartKind.Label, Color(Board.Areas, at)));
        if (date && r.Due is { } due) parts.Add(new(Day(texts, due), Kind: TickPartKind.Late));
        if (r.Done is not null) return [.. parts];
        if (item.Time is { } time) parts.Add(new(time.ToString("HH:mm", CultureInfo.InvariantCulture), Kind: TickPartKind.Accent));
        if (item.Minutes is { } minutes) parts.Add(new(PlainText.Of(texts, "list.minutes", ("n", N(minutes)))));
        if (item.Paused) parts.Add(new(PlainText.Of(texts, "item.paused")));
        if (item.StepOf > 0 && item.StepNo > 0)
        {
            var step = PlainText.Of(texts, "kind.step_of", ("n", N(item.StepNo)), ("of", N(item.StepOf)));
            parts.Add(new(item.Under is { } project ? step + " · " + project : step));
        }
        else if (item.Holds == "checklist" && item.LinesTotal > 0) parts.Add(new(PlainText.Of(texts, "board.n_of", ("n", N(item.LinesDone)), ("of", N(item.LinesTotal)))));
        else if (item.Rule is not null) parts.Add(new(item.Rotates ? PlainText.Of(texts, "today.rotates") : Bits.RuleWords(texts, item.Rule)));
        foreach (var label in Board.RowLabels.Where(l => l.ItemId == item.Id).Take(3)) parts.Add(new(label.Name));
        foreach (var slot in Board.Slots.Where(x => x.ItemId == item.Id).Take(1)) parts.Add(new(PlainText.Of(texts, "row.planned") + " " + Slots.PlannedAt(texts.Format, zone, slot.Span, Board.Today)));
        if (item.Google) parts.Add(new("Google"));
        return [.. parts];
    }

    private static string Day(TextSet texts, DateOnly day)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Column(b, day, texts.Format)]);
    }

    internal static string Weekday(DateOnly day) => "fmt.weekday_long." + (((int)day.DayOfWeek + 6) % 7 + 1).ToString(CultureInfo.InvariantCulture);

    internal static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    private sealed class DayText(DateOnly day, bool weekday) : IComponent
    {
        public void Write(ref Html h)
        {
            if (weekday) { new T(Weekday(day)).Write(ref h); h.Text(", "); }
            h.ColumnDate(day);
        }
    }
}

/// <summary>The one filter line: all, important, the people (when there is more than one), the areas with their mark, those with something due first. Several can be on.</summary>
internal sealed class ListChips(OneList list) : IComponent
{
    public void Write(ref Html h)
    {
        var board = list.Board;
        h.Open(Tag.Nav); h.Class("al-chips"u8); h.AttrT(Attr.AriaLabel, "items.filter.area");
        Chip(ref h, "/", !list.Filtered, null, new T("list.all"));
        foreach (var (a, k) in board.Areas.Select((a, k) => (a, k)).Where(x => list.Areas.Contains(x.a.Id)))
            Chip(ref h, list.Toggle("area", a.Id.ToString("D")), true, new AreaMark(a.Icon, OneList.Color(board.Areas, k)), new Text(a.Name));
        Chip(ref h, list.Toggle("important", "1"), list.Important, new Icon("star"), new T("list.important"));
        if (board.People.Length > 1)
            foreach (var p in board.People.OrderByDescending(p => p.Id == list.Me))
                Chip(ref h, list.Toggle("person", p.Id.ToString("D")), list.Persons.Contains(p.Id), new Avatar(p.Name) { Size = AvatarSize.Small }, p.Id == list.Me ? new T("list.me") : new Text(p.Name));
        var due = board.Rows.Where(r => r.Done is null && r.Due <= board.Today).Select(r => r.AreaId).ToHashSet();
        foreach (var (a, k) in board.Areas.Select((a, k) => (a, k)).Where(x => !x.a.Resting && !list.Areas.Contains(x.a.Id)).OrderByDescending(x => due.Contains(x.a.Id)))
            Chip(ref h, list.Toggle("area", a.Id.ToString("D")), false, new AreaMark(a.Icon, OneList.Color(board.Areas, k)), new Text(a.Name), "al-area");
        foreach (var l in board.Labels.Where(l => list.Labels.Contains(l.Id)))
            Chip(ref h, list.Toggle("label", l.Id.ToString("D")), true, null, new Text(l.Name));
        h.Close(Tag.Nav);
    }

    private static void Chip(ref Html h, string href, bool on, IComponent? mark, IComponent words, string? extra = null)
    {
        var link = new El(Tag.A).Set(Attr.Href, href).Class(on ? "al-chip on" : "al-chip");
        if (extra is not null) link.Class(extra);
        if (mark is not null) link.Add(mark);
        link.Add(words);
        if (on) link.Set(Attr.AriaCurrent, "true");
        link.Write(ref h);
    }
}
