using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// The history of a task, its own window behind "⋯" (docs/DECISIONS.md, 2026-12-28): who added it and when, the planned slot, the twelve months, who takes turns or shares it, and the last times as one list, each to take back.
/// The cross leads back to the task's window.
/// </summary>
[Page("/items/{id:guid}/history", "items.read")]
public sealed class HistoryPage(ReadItem read, ReadKeptTexts kept) : Page
{
    private ItemView _v = default!;
    private bool _canWrite;
    private KeptText[] _kept = [];
    private string _from = "/";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _from = Back.Path(c.Query("from"), "/");
        var r = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _v = r.Value;
        if (await c.Run(kept, _v.Item.Id) is { Ok: true } old) _kept = old.Value;
    }

    public override void Define(PageBody page)
    {
        var id = _v.Item.Id.ToString("D");
        var window = "/items/" + id + "/window?from=" + Uri.EscapeDataString(_from);
        var here = "/items/" + id + "/history?from=" + Uri.EscapeDataString(_from);
        List<IComponent> body = [new About(_v)];
        if (_v.Item.Rule is not null && _v.Months is { } months) body.Add(new Card("panel.months", new MonthSquares(months)));
        if (_v.Rota.Length > 0 || _v.Shared.Length > 0) body.Add(new Card(_v.Rota.Length > 0 ? "item.who_did" : "item.people", new PeopleRows(_v)));
        body.Add(new History(_v, _canWrite && _v.Parent is null, here));
        if (_kept.Length > 0) body.Add(new Card("item.kept", new RowList([.. _kept.Select(k => new ListRow(null, new Text(k.Title), new Text(k.Note)))])));
        page.Title("item.history").Place(_from.Split('?', '#')[0]).AddDialog(new DialogCard("item.history", window, [.. body], [], [], 'm') { CrossGoesBack = true });
        page.TitleOf(_v.Item.Title);
    }

    /// <summary>Who added it and when, and the slot calendar planned for the reader.</summary>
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
