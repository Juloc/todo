using Base.Core;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// One item as the base's item body (<see cref="ItemBody"/>): the facts at the left, at the right the note, a project's steps as a table (only the next one is "Next"), a checklist's lines, the twelve months of a chore,
/// the people and the history as a table (when, who, what). On a phone one column. The actions (done, move, edit, delete) are the page's one pill (the top bar on a phone). One service call (one batch of seven statements).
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
        // the way back and the title are in the top bar; every act is the page's (the base's ActionBar: a pill on a computer, the top bar on a phone)
        page.TitleOf(item.Title).Back(_back).Layout("stack").FitBarTitle();
        if (_fromGiven) page.Place(_back.Split('?')[0]);      // opened from Today, Today stays marked in the pill and the side list (the shell ignores a place this person cannot see)
        // Done's form stays in the page without a button of its own (the swapped part "item-bar"), so its post still swaps the parts the tick changes; a project's Done is its next step
        List<IComponent> forms = [];
        var actions = new List<IComponent>();
        // adding a line or a step: a checklist has no Done of its own, so it is its main action (and stands in a phone's top bar)
        void AddLine() { if (item.Holds is not null) actions.Add(new Button(item.Holds == "project" ? "lines.new_step" : "lines.new_line", item.Holds == "project" ? ButtonKind.Tonal : ButtonKind.Primary) { FormId = LineFormId, IconName = Ic.Plus }); }
        if (_canWrite && item.State == "open")
        {
            string? done = null, label = null;
            var closes = item.Holds == "project" ? _v.Lines.Count(l => l.State != "done") <= 1 : item.Rule is null;      // a task, a project's last step: the item is done after it
            if (item.Holds == "project") { if (Array.Find(_v.Lines, l => l.State != "done") is { } next) { done = "/items/" + next.Id.ToString("D") + "/done"; label = "item.step_done"; } }
            else if (item.Holds is null) { done = _here + "/done"; label = "bulk.done"; }
            if (done is not null) { forms.Add(DoneForm(done, closes)); actions.Add(new Button(label!, ButtonKind.Primary) { FormId = DoneFormId, IconName = Ic.Check }); }
            AddLine();
            actions.Add(new LinkButton("/items/bulk/move?id=" + item.Id.ToString("D") + BulkIds.NextPart(_fromGiven ? _here + "?from=" + Uri.EscapeDataString(_back) : _here), "bulk.move", ButtonKind.Tonal) { IconName = Ic.Calendar, Dialog = true, InMenu = item.Holds == "project" });      // a project has "New step" in its place: three words fit the bar, a fourth makes all of them icons
        }
        if (_canWrite)
        {
            if (item.State != "open") AddLine();      // a new step opens a project again
            actions.Add(new LinkButton(_here + "/edit", "common.edit", ButtonKind.Tonal) { IconName = Ic.Edit, Dialog = true });
            if (item.State == "open" && item.Kind == "chore") actions.Add(new LinkButton(_here + "/later", "item.done_earlier", ButtonKind.Quiet) { IconName = Ic.Clock, Dialog = true, InMenu = true });
            // milestone 5: the AI's helps on this item; the press asks at once, the page that opens shows the proposal
            void Ask(string path, string label, string id)
            {
                forms.Add(new Form(_here + path, new HiddenField("step", "ask")) { Id = id, Layout = "" });
                actions.Add(new Button(label, ButtonKind.Quiet) { FormId = id, IconName = Ic.Spark, InMenu = true });
            }
            if (_ai && item.Rule is null && item.Holds != "checklist") Ask("/steps-ai", "tai.steps.link", "item-steps-ai");
            if (_ai && (item.AreaName is null || item.Minutes is null)) Ask("/fill-ai", "tai.fill.link", "item-fill-ai");
            // delete at once, into the bin; the toast has Undo (decision 484). A step of a project is changed only through the line services: its Delete is the project's line delete (to the bin too, choice (1) of 13 Dec)
            Form? remove = null;
            if (_v.Parent is { } parent)
                remove = new Form("/items/" + parent.ToString("D") + "/lines", new HiddenField("do", "delete"), new HiddenField("line", item.Id.ToString("D")), new HiddenField("next", _back)) { Id = DeleteFormId, Layout = "" };
            else if (item.Household || _v.Mine)
                remove = new Form(_here + "/delete", new HiddenField("version", item.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)), new HiddenField("next", _back)) { Id = DeleteFormId, Layout = "" };
            if (remove is not null) { forms.Add(remove); actions.Add(new Button("common.delete", ButtonKind.QuietDanger) { FormId = DeleteFormId, IconName = Ic.Trash }); }
        }
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });

        var sections = new List<ItemSection>();
        if (_v.Note.Length > 0) sections.Add(new ItemSection("form.note", new El(Tag.P, new Text(_v.Note))));
        if (item.Holds is { } holds)
        {
            var add = new Form(_here + "/lines",
                new FormControl("title", holds == "project" ? "lines.new_step" : "lines.new_line", Form, maxLength: 200).LabelHidden(holds == "project" ? "lines.new_step" : "lines.new_line").Required().Hints("off"),
                new HiddenField("do", "add"), new HiddenField("next", _here)) { Id = LineFormId, Layout = "" };      // Enter adds, or the button of the page's bar; pressed with nothing typed it puts the cursor in the field
            // the ticks of both swap the parts of Swaps.Item (the add form stays outside, so what is typed stays); a table stands without a card of its own, a list of lines in one
            var body = new SwapPart("item-lines", holds == "project" ? new El(Tag.Div, new StepsTable(_v, _canWrite, _here)).Class("steps-table") : new Lines(_v, _canWrite, _here));
            IComponent[] both = _canWrite ? [body, holds == "project" ? new Card(null, add) : add, GBits.Words((ref Html h) => h.Use("p/LineForm.js"))] : [body];
            sections.Add(holds == "project" ? ItemSection.Plain(new T("lines.steps"), new El(Tag.Div, both).Class("stack"))
                : new ItemSection("lines.checklist", new El(Tag.Div, both).Class("stack")));
        }
        if (item.Kind == "chore" && _v.Months is { } months) sections.Add(new ItemSection("panel.months", new SwapPart("item-months", new MonthSquares(months))));
        if (_v.Rota.Length > 0 || _v.Shared.Length > 0) sections.Add(new ItemSection(item.Kind == "chore" && _v.Rota.Length > 0 ? "item.who_did" : "item.people", new SwapPart("item-people", new PeopleRows(_v))));
        sections.Add(ItemSection.Plain(new T("item.history"), new SwapPart("item-history", new History(_v, _canWrite, _here))));
        page.Add(new ItemBody(new ItemSpec { BackHref = _back, Facts = ItemDetails.Of(_v), FactsTitleKey = "item.details", Sections = sections }));
        page.Add(new SwapPart("item-bar", new El(Tag.Div, [.. forms])));      // last, so the empty forms push nothing down; always written, so a form that goes (the last step done) goes in the swap too
    }

    private const string DoneFormId = "item-done";
    private const string DeleteFormId = "item-delete";
    private const string LineFormId = "line-form";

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

    /// <summary>The steps of a project as the base's table (number, step with its ring, size, when, state): only the next open step is "Next", the others are "After"; a done step says when. The row's menu moves it up and down and removes it.</summary>
    private sealed class StepsTable(ItemView v, bool canWrite, string here) : IComponent
    {
        private readonly record struct Step(int No, LineRow Line, bool Next);

        public void Write(ref Html h)
        {
            if (v.Lines.Length == 0) { new Muted(new T("lines.empty.project")).Write(ref h); return; }
            var action = "/items/" + v.Item.Id.ToString("D") + "/lines";
            var open = v.Item.State == "open";
            var last = v.Lines.Count(l => l.State != "done") <= 1;
            var nextAt = Array.FindIndex(v.Lines, l => l.State != "done");
            var rows = v.Lines.Select((l, k) => new Step(k + 1, l, k == nextAt)).ToArray();
            var count = rows.Length;
            var write = canWrite;
            var back = here;
            Column<Step>[] columns =
            [
                new("lines.col.step", (ref Html h, Step r) => Title(ref h, r, write, back, open, last)) { Wrap = true, KeepWide = true },
                new("lines.col.size", static (ref Html h, Step r) => { if (r.Line.Minutes is { } m) h.T("lines.min", [("n", m)]); else h.Text("–"); }) { Width = ColumnWidth.Small, From = ColumnFrom.M, PhoneText = static r => r.Line.Minutes is null ? "" : null },
                new("lines.col.when", static (ref Html h, Step r) => { if (r.Line.State == "done" && r.Line.DoneOn is { } on) { h.ShortDate(on); } else h.Text("–"); }) { Width = ColumnWidth.Narrow, From = ColumnFrom.M, PhoneText = static r => r.Line.State == "done" && r.Line.DoneOn is not null ? null : "" },
                new("items.col.state", static (ref Html h, Step r) =>
                {
                    if (r.Line.State == "done") StateTag.Write(ref h, "ok", "today.state.done", icon: Ic.CheckCircle);
                    else if (r.Next) StateTag.Write(ref h, "waiting", "lines.state.next", icon: Ic.Bolt);
                    else StateTag.Write(ref h, "hidden", "lines.state.after", icon: Ic.Clock);
                }) { State = true },
            ];
            new Table<Step>(rows, columns, "lines.empty.project")
            {
                LabelKey = "lines.steps",
                Explorer = true,
                Key = "steps",
                ShowActionsOnPhone = true,
                Actions = write ? (ref Html h, Step r) => StepActions.Write(ref h, action, r.Line.Id, r.No - 1, count, back) : null,
            }.Write(ref h);
        }

        private static void Title(ref Html h, Step r, bool canWrite, string here, bool open, bool last)
        {
            var line = r.Line;
            var done = line.State == "done";
            var id = line.Id.ToString("D");
            if (!canWrite || (done && line.CompletionId is null)) { TaskCell.Static(ref h, Ic.CheckCircle, line.Title, "/items/" + id, done, []); return; }
            new TickCell(line.Title, "/items/" + id, "/items/" + id + "/done", "row.tick")
            {
                Done = done,
                DoneAction = done ? "/completions/" + line.CompletionId!.Value.ToString("D") + "/remove" : null,
                DoneLabelKey = "row.untick",
                Fields = done ? [("next", here)] : [("cid", Guid.CreateVersion7().ToString("D")), ("next", here)],
                SwapParts = Swaps.WhileOpen(Swaps.Item, open, !done && last),
                AnchorId = TaskCell.Anchor(line.Id),
            }.Write(ref h);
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
