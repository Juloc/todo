using Base.Core;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;
using ItemHead = Todo.Components.ItemHead;   // base 2.0.1-dev.66 adds Base.Ui.ItemHead (wave 1); this page keeps its own

namespace Todo.Pages;

/// <summary>
/// One item (B2, the owner's mockup "Open entry", 2026-12-09): two columns on a computer. Left what happened and what is to do: a project's steps as a numbered table (only the next one is "Next", the rest grey), a checklist's lines, and the history
/// as a table (when, who, what). Right the details, the twelve months of a chore, and the people; the numbers (last done, usual gap, last 30 days) only for a chore, a checklist and a project show their progress instead. On a phone one column.
/// The actions are one pill with words (done, edit, move, delete). One service call (one batch of seven statements).
/// </summary>
[Page("/items/{id:guid}", "items.read")]
public sealed class ItemPage(ReadItem read, ReadAiChoice aiChoice, TodoBadges badges, ReadToday readToday) : Page
{
    private ItemView _v = default!;
    private bool _canWrite;
    private string _here = "/";
    private string _back = "/items";      // the list the row was opened from (?from=, a local path, Back.Path)
    private bool _fromGiven;              // ?from= was a local path that Back.Path accepted: the page then names that place (decision 570)
    private bool _ai;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
        await badges.Ensure(c, readToday);      // the first page after a start (a link from a reminder) shows the menu's counts too
        _here = "/items/" + _v.Item.Id.ToString("D");
        _back = Back.Path(c.Query("from"), "/items");
        _fromGiven = Base.Service.RequestChecks.LocalOrNull(c.Query("from")) is not null;
        // milestone 5: the AI's helps on this page show only when the AI can be used (a failure to ask is no failure of the page)
        if (_canWrite && _v.Item.State == "open" && await c.Run(aiChoice, new Base.Service.None()) is { Ok: true } ai) _ai = ai.Value.Available;
    }

    public override void Define(PageBody page)
    {
        var item = _v.Item;
        // the way back and the title are in the top bar; edit and "..." (done earlier, delete) at the top; Done and Move are the page's actions (the base's ActionBar, below)
        page.TitleOf(item.Title).Back(_back).Layout("stack");
        if (_fromGiven) page.Place(_back.Split('?')[0]);      // opened from Today, Today stays marked in the pill and the side list (the shell ignores a place this person cannot see)
        if (_canWrite) page.Action(new LinkButton(_here + "/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Dialog = true });
        List<MenuItem> more = [];
        if (_canWrite && item.State == "open" && item.Kind == "chore") more.Add(MenuItem.Link("item.done_earlier", _here + "/later", Ic.Clock, dialog: true));
        // at once, into the bin; the toast has Undo (decision 484). A step of a project is changed only through the line services: its Delete is the project's line delete (to the bin too, choice (1) of 13 Dec)
        if (_canWrite && _v.Parent is { } parent) more.Add(MenuItem.Post("common.delete", "/items/" + parent.ToString("D") + "/lines", Ic.Trash, true, ("do", "delete"), ("line", item.Id.ToString("D")), ("next", _back)));
        else if (_canWrite && (item.Household || _v.Mine)) more.Add(MenuItem.Post("common.delete", _here + "/delete", Ic.Trash, true, ("version", item.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("next", _back)));
        if (more.Count > 0) page.Action(new Menu("common.more_choices", [.. more]));
        // on a phone the same lines are the first group of the bar's one "⋮" (decision 523); the page's own pencil and "⋮" are hidden there (app.css)
        List<MenuItem> head = [];
        if (_canWrite) head.Add(MenuItem.Link("common.edit", _here + "/edit", Ic.Edit, dialog: true));
        head.AddRange(more);
        if (head.Count > 0) page.HeadMenu([.. head]);
        var left = new List<IComponent> { new SwapPart("item-head", new ItemHead(_v)), new SwapPart("item-facts", new ItemFactRows(_v)) };      // the bar of Done and Move follows the facts (below)
        // Done (primary) and Move are the page's actions (ENTSCHEIDUNGEN 21.12.: never a loose button in the content): the base's ActionBar puts the main one into the top bar on a phone (an icon) and the page head on a computer,
        // the rest behind the bar's one "⋮". The Done form stays in the page without a button of its own (the swapped part "item-bar"), so its post still swaps the parts the tick changes; a project's Done is its next step
        List<IComponent> forms = [];
        var actions = new List<IComponent>();
        if (_canWrite && item.State == "open")
        {
            string? done = null, label = null;
            var closes = item.Holds == "project" ? _v.Lines.Count(l => l.State != "done") <= 1 : item.Rule is null;      // a task, a project's last step: the item is done after it
            if (item.Holds == "project") { if (Array.Find(_v.Lines, l => l.State != "done") is { } next) { done = "/items/" + next.Id.ToString("D") + "/done"; label = "item.step_done"; } }
            else if (item.Holds is null) { done = _here + "/done"; label = "bulk.done"; }
            if (done is not null) { forms.Add(DoneForm(done, closes)); actions.Add(new Button(label!, ButtonKind.Primary) { FormId = DoneFormId, IconName = Ic.Check }); }
            actions.Add(new LinkButton("/items/bulk/move?id=" + item.Id.ToString("D") + BulkIds.NextPart(_fromGiven ? _here + "?from=" + Uri.EscapeDataString(_back) : _here), "bulk.move", ButtonKind.Tonal) { IconName = Ic.Clock, Dialog = true });
        }
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]));
        left.Add(new SwapPart("item-bar", [.. forms]));      // always written, so a form that goes (the last step done) goes in the swap too
        var right = new List<IComponent>();
        if (item.Holds is { } holds)
        {
            var add = new Form(_here + "/lines",
                new FormControl("title", holds == "project" ? "lines.new_step" : "lines.new_line", Form, maxLength: 200).LabelHidden(holds == "project" ? "lines.new_step" : "lines.new_line").Hints("off"),
                new HiddenField("do", "add"), new HiddenField("next", _here),
                new Button("lines.add", ButtonKind.Tonal) { IconName = Ic.Plus }) { Id = "line-form", Layout = "line" };
            IComponent body = holds == "project" ? new StepsTable(_v, _canWrite, _here) : new Lines(_v, _canWrite, _here);      // the ticks of both swap the parts of Swaps.Item (the add form stays outside, so what is typed stays)
            left.Add(new Card(holds == "project" ? "lines.steps" : "lines.checklist", _canWrite ? [new SwapPart("item-lines", body), add] : [new SwapPart("item-lines", body)]));
        }
        if (_ai)
        {
            var helps = new List<IComponent>(2);
            if (item.Rule is null && item.Holds != "checklist") helps.Add(new LinkButton(_here + "/steps-ai", "tai.steps.link", ButtonKind.Tonal) { IconName = Ic.Star });
            if (item.AreaName is null || item.Minutes is null) helps.Add(new LinkButton(_here + "/fill-ai", "tai.fill.link", ButtonKind.Tonal) { IconName = Ic.Star });
            if (helps.Count > 0) left.Add(new El(Tag.Div, [.. helps]).Class("item-actions"));
        }
        left.Add(new SwapPart("item-history", _v.History.Length > 0 || item.Holds is null ? new IComponent[] { new HistoryFold(_v, _v.History.Length == 0 ? new EmptyState(Ic.Clock, "item.history.empty", null) : new History(_v, _canWrite, _here)) } : []));
        if (item.Kind == "chore" && _v.Months is { } months) right.Add(new Card("panel.months", new MonthSquares(months)));
        if (_v.Rota.Length > 0 || _v.Shared.Length > 0) right.Add(new Card(item.Kind == "chore" && _v.Rota.Length > 0 ? "item.who_did" : "item.people", new PeopleRows(_v)));
        var cols = new List<IComponent> { new El(Tag.Div, [.. left]).Class("item-left") };
        if (right.Count > 0) cols.Add(new SwapPart("item-side", new El(Tag.Aside, [.. right]).Class("item-right")));
        page.Add(new El(Tag.Div, new El(Tag.Div, [.. cols]).Class("item-grid")).Class("item-wrap"));
    }

    private const string DoneFormId = "item-done";

    /// <summary>The item's own Done (a project's next step): a form without a button of its own (the button is the page's main action, <c>form=</c> this id) that posts in the background and swaps the parts of the page the tick changes (<see cref="Swaps.WhileOpen"/>: a Done that closes the item loads the page); without script the plain post (PAGE-01).</summary>
    private Base.Ui.Form DoneForm(string action, bool closes) =>
        new(action, new HiddenField("cid", Guid.CreateVersion7().ToString("D")), new HiddenField("next", _here)) { Id = DoneFormId, Layout = "", SwapParts = Swaps.WhileOpen(Swaps.Item, true, closes) };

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
            if (v.Rota.Length > 0)
                foreach (var s in v.Rota)
                    rows.Add(Person(s.Name ?? "", null, (ref Html w) =>
                    {
                        w.Plural("item.times", s.Times);
                        if (Array.IndexOf(v.AwayToday, s.User) >= 0) { w.Text(" · "); w.T("item.who.away"); }
                        if (v.Next is { } next && next.User == s.User) { w.Text(" · "); w.T("item.who.next"); }
                    }));
            else if (i.AssigneeName is { } name) rows.Add(Person(name, "item.who.given"));
            else rows.Add(new Base.Ui.ListRow(null, new T(Bits.Whose(i.Household)), null));
            foreach (var p in v.Shared) rows.Add(Person(p.Name, "item.who.shared_short"));
            new RowList(rows).Write(ref h);
        }
    }

    /// <summary>The steps of a project as a numbered table (when, size, state): only the next open step is "Next", the others are grey "After"; a done step says when. The arrows and the removal stand at the end of the row.</summary>
    private sealed class StepsTable(ItemView v, bool canWrite, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            if (v.Lines.Length == 0) { h.Open(Tag.P); h.Class("muted small"u8); h.T("lines.empty.project"); h.Close(Tag.P); return; }
            var action = "/items/" + v.Item.Id.ToString("D") + "/lines";
            h.Open(Tag.Div); h.Class("steps-wrap"u8);
            h.Open(Tag.Table); h.Class("lines-table steps-table"u8);
            h.Open(Tag.Thead); h.Open(Tag.Tr);
            foreach (var k in new[] { "lines.col.nr", "lines.col.step", "lines.col.size", "lines.col.when", "items.col.state" }) { h.Open(Tag.Th); h.Set(Attr.Scope, "col"); h.T(k); h.Close(Tag.Th); }
            h.Open(Tag.Th); h.Close(Tag.Th);
            h.Close(Tag.Tr); h.Close(Tag.Thead);
            h.Open(Tag.Tbody);
            var nextShown = false;
            var open = v.Item.State == "open";
            var last = v.Lines.Count(l => l.State != "done") <= 1;
            for (var k = 0; k < v.Lines.Length; k++)
            {
                var line = v.Lines[k];
                var done = line.State == "done";
                var isNext = !done && !nextShown;
                if (isNext) nextShown = true;
                h.Open(Tag.Tr); h.Class(done ? "step-done"u8 : isNext ? "step-next"u8 : "step-later"u8);
                Bits.RowId(ref h, line.Id);
                h.Open(Tag.Td); h.Class("num"u8); h.Number(k + 1); h.Close(Tag.Td);
                h.Open(Tag.Td); h.Class("step-title"u8);
                (string Name, string Value)[] title = [("title", line.Title)];
                h.Open(Tag.Span); h.Class("tick-cell"u8);
                if (!canWrite) { h.Open(Tag.Span); h.Class("tick-button"u8); h.Class("static"u8); if (done) h.Class("done"u8); h.Set(Attr.AriaHidden, "true"); Icon.Write(ref h, Ic.Check); h.Close(Tag.Span); }
                else if (done && line.CompletionId is { } cid) TickButton.Write(ref h, "", true, "row.untick", "/completions/" + cid.ToString("D") + "/remove", title, [("next", here)], Swaps.WhileOpen(Swaps.Item, open, false), swapFocus: line.Id.ToString("D"));
                else TickButton.Write(ref h, "/items/" + line.Id.ToString("D") + "/done", done, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", here)], Swaps.WhileOpen(Swaps.Item, open, last), swapFocus: line.Id.ToString("D"));
                h.Open(Tag.Span); h.Class("line-title"u8); h.Text(line.Title); h.Close(Tag.Span);
                h.Close(Tag.Span);
                h.Close(Tag.Td);
                h.Open(Tag.Td); if (line.Minutes is { } m) h.T("lines.min", [("n", m)]); else h.Text("–"); h.Close(Tag.Td);
                h.Open(Tag.Td); if (done && line.DoneOn is { } on) { h.T("lines.done_on"); h.Text(" "); h.ShortDate(on); } else h.Text("–"); h.Close(Tag.Td);
                h.Open(Tag.Td);
                if (done) StateTag.Write(ref h, "ok", "today.state.done", icon: Ic.CheckCircle);
                else if (isNext) StateTag.Write(ref h, "waiting", "lines.state.next", icon: Ic.Bolt);
                else StateTag.Write(ref h, "hidden", "lines.state.after", icon: Ic.Clock);
                h.Close(Tag.Td);
                h.Open(Tag.Td); h.Class("row-btns"u8);
                if (canWrite)
                {
                    StepMenu.Write(ref h, action, line.Id, k, v.Lines.Length, here);
                }
                h.Close(Tag.Td);
                h.Close(Tag.Tr);
            }
            h.Close(Tag.Tbody); h.Close(Tag.Table); h.Close(Tag.Div);
        }
    }

    /// <summary>The newest completions as a table: when, who, what (a step done, entered afterwards, how late), and a removal of the item's own (into the trash, with undo).</summary>
    private sealed class History(ItemView v, bool canWrite, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("table-wrap"u8);
            h.Open(Tag.Table); h.Class("lines-table history-table"u8);
            h.Open(Tag.Thead); h.Open(Tag.Tr);
            foreach (var k in new[] { "history.col.when", "history.col.who", "history.col.what" }) { h.Open(Tag.Th); h.Set(Attr.Scope, "col"); h.T(k); h.Close(Tag.Th); }
            h.Open(Tag.Th); h.Close(Tag.Th);
            h.Close(Tag.Tr); h.Close(Tag.Thead);
            h.Open(Tag.Tbody);
            foreach (var k in v.History.Length > 8 ? v.History[..8] : v.History)
            {
                h.Open(Tag.Tr);
                h.Open(Tag.Td); if (k.Source == "tap") h.Stamp(k.DoneAt); else h.ShortDate(k.DoneOn); h.Close(Tag.Td);
                h.Open(Tag.Td); h.Open(Tag.Span); h.Class("who"u8);
                if (k.DoneByName is { } name) { new Avatar(name).Write(ref h); h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span); } else h.T("year.gone");
                h.Close(Tag.Span); h.Close(Tag.Td);
                h.Open(Tag.Td);
                if (k.ItemId != v.Item.Id) h.T("history.step_done", "title", k.ItemTitle);
                else h.T("item.done");
                if (k.Source == "later") { h.Text(" · "); h.T("row.entered"); }
                else if (k.DueOn is { } due && k.DoneOn > due) { h.Text(" · "); h.Plural("item.late_by", k.DoneOn.DayNumber - due.DayNumber); }
                h.Close(Tag.Td);
                h.Open(Tag.Td); h.Class("row-btns"u8);
                if (canWrite && k.ItemId == v.Item.Id) PostButton.Write(ref h, "/completions/", k.Id, "/remove", "item.remove", ButtonKind.Quiet, Ic.Trash, true, ("next", here));
                h.Close(Tag.Td);
                h.Close(Tag.Tr);
            }
            h.Close(Tag.Tbody); h.Close(Tag.Table); h.Close(Tag.Div);
        }
    }
}

/// <summary>"Done earlier": one date (yesterday by default, at most a year back), posted like a tick with that day.</summary>
[Page("/items/{id:guid}/later", "items.write")]
public sealed class LaterPage(ReadItem read) : Page
{
    private ItemView _v = default!;
    private string _back = "/";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
        _back = "/items/" + _v.Item.Id.ToString("D");
    }

    public override void Define(PageBody page)
    {
        const string id = "later-form";
        var yesterday = Days.Text(_v.Today.AddDays(-1));
        page.TitleOf(_v.Item.Title).AddDialog(new DialogCard("later.title", _back,
            [new Form(_back + "/done",
                new FormControl("on", "later.day", Form, ControlKind.Date, start: yesterday).Range(Days.Text(_v.Today.AddDays(-365)), Days.Text(_v.Today)).Required(),
                new HiddenField("cid", Guid.CreateVersion7().ToString("D")),
                new HiddenField("next", _back)) { Id = id }],
            [], [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("later.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 's'));
    }
}

/// <summary>
/// Deleting an item (decision 484): a post at once, no question; the item goes to the bin for 30 days and the toast says what, with Undo. The post names the version the page showed. No page of its own (a get answers 405).
/// </summary>
[Page("/items/{id:guid}/delete", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class ItemDeletePage(DeleteItem delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var version = int.TryParse(form.Get("version"), out var v) ? v : 0;
        var result = await c.Run(delete, new ItemVersion(id, version));
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(Back.Path(Back.Next(c, form), "/items"), "hint.deleted", null, Back.UndoItems("id=" + id.ToString("D"), Back.Next(c, form)), new HintItem("item", id));
    }
}

/// <summary>Takes items out of the bin (the Undo of a delete): by <c>id</c>, or all that went in at one moment (<c>at</c>, a bulk delete). Within 30 days, for what the person could see and may delete. Leads back with "Taken back".</summary>
[Page("/items/restore", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class ItemsRestorePage(RestoreItems restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ids = Guid.TryParse(c.Query("id"), out var one) ? new[] { one } : null;
        DateTimeOffset? at = long.TryParse(c.Query("at"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        var result = await c.Run(restore, new RestoreInput(ids, at));
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(Back.Path(Back.Next(c, form), "/items"), "hint.restored");
    }
}
