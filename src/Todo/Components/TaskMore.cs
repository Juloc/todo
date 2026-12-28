using System.Globalization;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Pages;

namespace Todo.Components;

/// <summary>
/// The end of the task's window, folded: who made it and when, a chore's twelve months and the way to enter a completion afterwards, who takes turns or shares it, the planned slot, the completions (each to take back), a project's order
/// of steps and the AI's helps. Every part stands in a tray, never on the bare ground.
/// </summary>
internal sealed class TaskMore(ItemView v, bool canWrite, string here, bool ai, bool aiOff, bool open) : IComponent
{
    public void Write(ref Html h)
    {
        var item = v.Item;
        var id = item.Id.ToString("D");
        var writes = canWrite && v.Parent is null;
        var openItem = item.State == "open";
        var parts = new List<IComponent> { new Card(null, new About(v)) };
        if (item.Kind == "chore" && v.Months is { } months) parts.Add(new Card("panel.months", new MonthSquares(months)));
        if (v.Rota.Length > 0 || v.Shared.Length > 0) parts.Add(new Card(item.Kind == "chore" && v.Rota.Length > 0 ? "item.who_did" : "item.people", new PeopleRows(v)));
        parts.Add(new Card("item.history", new History(v, writes, here)));
        if (writes && openItem && item.Holds == "project" && v.Lines.Length > 1) parts.Add(new Card("win.order", new Order(v, here)));
        if (writes && openItem)
        {
            var keys = new List<IComponent>();
            if (item.Kind == "chore") keys.Add(new LinkButton("/items/" + id + "/later", "item.done_earlier", ButtonKind.Tonal) { IconName = Ic.Clock, Dialog = true });
            // the press asks at once, the card that opens shows the proposal; not switched on yet, the card says what is sent and has the key that switches it on
            if ((ai || aiOff) && item.Rule is null && item.Holds != "checklist") keys.Add(Ask("/steps-ai", "tai.steps.link"));
            if ((ai || aiOff) && (item.AreaName is null || item.Minutes is null)) keys.Add(Ask("/fill-ai", "tai.fill.link"));
            if (keys.Count > 0) parts.Add(new El(Tag.Div, [.. keys]).Class("cluster"));
        }
        new FoldCard("win.more", [new El(Tag.Div, [.. parts]).Class("stack")]) { Quiet = true, Open = open }.Write(ref h);
    }

    private IComponent Ask(string path, string label)
    {
        var at = "/items/" + v.Item.Id.ToString("D") + path;
        return aiOff ? new LinkButton(at, label, ButtonKind.Tonal) { IconName = Ic.Spark, Dialog = true } : new PostButton(at, label) { IconName = Ic.Spark, Fields = [("step", "ask")] };
    }

    /// <summary>Who made it and when, and the slot calendar planned for the reader.</summary>
    private sealed class About(ItemView v) : IComponent
    {
        public void Write(ref Html h)
        {
            if (v.Created is { } made)
            {
                h.Open(Tag.P);
                if (v.Creator is { } by) { h.T("win.created_by", "name", by); h.Text(" · "); h.ShortDate(made); }
                else { h.T("win.created"); h.Text(" "); h.ShortDate(made); }
                h.Close(Tag.P);
            }
            if (v.PlannedSlot is { } slot)
            {
                h.Open(Tag.P); h.T("item.f.planned"); h.Text(": ");
                h.ShortDate(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.Start, h.Context.Zone).DateTime)); h.Text(", "); h.Clock(slot.Start); h.Text("–"); h.Clock(slot.End);
                h.Close(Tag.P);
            }
        }
    }

    /// <summary>A project's steps with the keys that move them up and down.</summary>
    private sealed class Order(ItemView v, string here) : IComponent
    {
        public void Write(ref Html h) => new RowList(v.Lines.Select((line, k) =>
        {
            List<IComponent> keys = [];
            if (k > 0) keys.Add(Move(line.Id, "up", "lines.up", Ic.Up));
            if (k < v.Lines.Length - 1) keys.Add(Move(line.Id, "down", "lines.down", Ic.Down));
            return new Base.Ui.ListRow(null, new Text(line.Title), null, [.. keys]);
        })).Write(ref h);

        private PostButton Move(Guid line, string act, string label, string icon) =>
            new(here, label) { Kind = ButtonKind.Quiet, IconName = icon, IconOnly = true, Fields = [("do", act), ("line", line.ToString("D"))] };
    }

    /// <summary>
    /// The people: who it is given to, who takes turns (with how often each did it, whose turn is next, who is away), who a private item is shared with. A round mark with the initial, the name, and a word at the right (never a colour for a person).
    /// </summary>
    private sealed class PeopleRows(ItemView v) : IComponent
    {
        private static Base.Ui.ListRow Person(string name, string? noteKey, PutWords? note = null) =>
            new(new Avatar(name), new Text(name), noteKey is not null ? new T(noteKey) : note is not null ? GBits.Words(note) : null);

        public void Write(ref Html h)
        {
            var i = v.Item;
            List<IComponent> rows = [];
            // one row a person: who is also shared with says so beside the rest
            var listed = new HashSet<Guid>();
            bool Also(Guid user) { listed.Add(user); return Array.Exists(v.Shared, p => p.Id == user); }
            if (v.Rota.Length > 0)
                foreach (var s in v.Rota)
                {
                    var shared = Also(s.User);
                    rows.Add(Person(s.Name ?? "", null, (ref Html w) =>
                    {
                        w.Plural("item.times", s.Times);
                        if (Array.IndexOf(v.AwayToday, s.User) >= 0) { w.Text(" · "); w.T("item.who.away"); }
                        if (v.Next is { } next && next.User == s.User) { w.Text(" · "); w.T("item.who.next"); }
                        if (shared) { w.Text(" · "); w.T("item.who.shared_short"); }
                    }));
                }
            else if (i.AssigneeName is { } name)
            {
                if (i.AssigneeId is { } given && Also(given)) rows.Add(Person(name, null, static (ref Html w) => { w.T("item.who.given"); w.Text(" · "); w.T("item.who.shared_short"); }));
                else rows.Add(Person(name, "item.who.given"));
            }
            else rows.Add(new Base.Ui.ListRow(null, new T(Bits.Whose(i.Household)), null));
            foreach (var p in v.Shared) if (!listed.Contains(p.Id)) rows.Add(Person(p.Name, "item.who.shared_short"));
            new RowList(rows).Write(ref h);
        }
    }

    /// <summary>The newest completions as the base's table under its heading (with how often and when last): when, who, what (a step done, entered afterwards, how late), and a removal of the item's own (into the trash, with undo).</summary>
    private sealed class History(ItemView v, bool canWrite, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            if (v.History.Length == 0) { new Muted(new T("item.history.empty")).Write(ref h); return; }
            if (HistoryLine.Of(v.Last?.DoneOn, v.Total) is { } newest)
            {
                new Muted(Todo.Pages.GBits.Words((ref Html w) => { w.Plural("item.times", v.Total); w.Text(", "); w.T("item.history.last_on"); w.Text(" "); w.ShortDate(newest); })).Write(ref h);
            }
            var item = v.Item.Id;
            var write = canWrite;
            var back = here;
            Column<CompletionRow>[] columns =
            [
                new("history.col.when", static (ref Html h, CompletionRow k) => { if (k.Source == "tap") h.Stamp(k.DoneAt); else h.ShortDate(k.DoneOn); }) { Width = ColumnWidth.Medium },
                new("history.col.who", static (ref Html h, CompletionRow k) => { if (k.DoneByName is { } name) h.Text(name); else h.T("year.gone"); }) { Width = ColumnWidth.Narrow },
                new("history.col.what", (ref Html h, CompletionRow k) =>
                {
                    if (k.ItemId != item) h.T("history.step_done", "title", k.ItemTitle);
                    else h.T("item.done");
                    if (k.Source == "later") { h.Text(" · "); h.T("row.entered"); }
                    else if (k.DueOn is { } due && k.DoneOn > due) { h.Text(" · "); h.Plural("item.late_by", k.DoneOn.DayNumber - due.DayNumber); }
                }) { Wrap = true },
            ];
            new Table<CompletionRow>(v.History.Length > 8 ? v.History[..8] : v.History, columns, "item.history.empty")
            {
                LabelKey = "item.history",
                Explorer = true,
                Key = "history",
                ShowActionsOnPhone = true,
                Actions = write ? (ref Html h, CompletionRow k) => { if (k.ItemId == item) RowAction.Post(ref h, "/completions/", k.Id, "/remove", "item.remove", Ic.Trash, RowKind.Danger, "do", "1", back); else RowAction.Gap(ref h); } : null,
            }.Write(ref h);
        }
    }
}
