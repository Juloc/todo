using Base.Core;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// One item (B2, the owner's mockup "Open entry", 2026-12-09): two columns on a computer. Left what happened and what is to do: a project's steps as a numbered table (only the next one is "Next", the rest grey), a checklist's lines, and the history
/// as a table (when, who, what). Right the details, the twelve months of a chore, and the people; the numbers (last done, usual gap, last 30 days) only for a chore, a checklist and a project show their progress instead. On a phone one column.
/// The actions are one pill with words (done, edit, move, delete). One service call (one batch of seven statements).
/// </summary>
[Page("/items/{id:guid}", "items.read")]
public sealed class ItemPage(ReadItem read, ReadAiChoice aiChoice) : Page
{
    private ItemView _v = default!;
    private bool _canWrite;
    private string _here = "/";
    private bool _ai;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
        _here = "/items/" + _v.Item.Id.ToString("D");
        // milestone 5: the AI's helps on this page show only when the AI can be used (a failure to ask is no failure of the page)
        if (_canWrite && _v.Item.State == "open" && await c.Run(aiChoice, new Base.Service.None()) is { Ok: true } ai) _ai = ai.Value.Available;
    }

    public override void Define(PageBody page)
    {
        var item = _v.Item;
        page.TitleOf(item.Title).Back("/items").Layout("stack");
        page.Action(new Tags(_v));
        page.Add(new Head(_v));
        var left = new List<IComponent>();
        var right = new List<IComponent>();
        if (item.Holds is { } holds)
        {
            var add = new Form(_here + "/lines",
                new FormControl("title", holds == "project" ? "lines.new_step" : "lines.new_line", Form, maxLength: 200).LabelHidden(holds == "project" ? "lines.new_step" : "lines.new_line").Hints("off"),
                new HiddenField("do", "add"), new HiddenField("next", _here),
                new Button("lines.add", ButtonKind.Tonal) { IconName = Ic.Plus }) { Id = "line-form", Layout = "line" };
            IComponent body = holds == "project" ? new StepsTable(_v, _canWrite, _here) : new Lines(_v, _canWrite, _here);
            left.Add(new Card(holds == "project" ? "lines.steps" : "lines.checklist", _canWrite ? [body, add] : [body]));
        }
        if (_ai)
        {
            var helps = new List<IComponent>(2);
            if (item.Rule is null && item.Holds != "checklist") helps.Add(new LinkButton(_here + "/steps-ai", "tai.steps.link", ButtonKind.Tonal) { IconName = Ic.Star });
            if (item.AreaName is null || item.Minutes is null) helps.Add(new LinkButton(_here + "/fill-ai", "tai.fill.link", ButtonKind.Tonal) { IconName = Ic.Star });
            if (helps.Count > 0) left.Add(new El(Tag.Div, [.. helps]).Class("item-actions"));
        }
        if (_v.History.Length > 0 || item.Holds is null) left.Add(new Card("item.history", _v.History.Length == 0 ? new EmptyState(Ic.Clock, "item.history.empty", null) : new History(_v, _canWrite, _here)));
        right.Add(new Card("panel.facts", new Details(_v)));
        if (item.Kind == "chore" && _v.Months is { } months) right.Add(new Card("panel.months", new MonthSquares(months)));
        var people = new PeopleRows(_v);
        right.Add(new Card(item.Kind == "chore" && _v.Rota.Length > 0 ? "item.who_did" : "item.people", people));
        page.Add(new El(Tag.Div, new El(Tag.Div, new El(Tag.Div, [.. left]).Class("item-left"), new El(Tag.Aside, [.. right]).Class("item-right")).Class("item-grid")).Class("item-wrap"));
        // the actions of the item are one pill at the bottom (UI-25) with a word on every button (D9): done, edit, move, delete (only the owner deletes a private item, the service says so too; a household item any adult)
        List<IComponent> pill = [];
        if (_canWrite && item.State == "open")
        {
            if (item.Holds == "project")
            {
                if (Array.Find(_v.Lines, l => l.State != "done") is { } next)
                    pill.Add(new PostButton("/items/" + next.Id.ToString("D") + "/done", "item.step_done") { Kind = ButtonKind.Primary, IconName = Ic.Check, Mini = false, Fields = [("cid", Guid.CreateVersion7().ToString("D")), ("next", _here)] });
            }
            else if (item.Holds is null)
                pill.Add(new PostButton(_here + "/done", "bulk.done") { Kind = ButtonKind.Primary, IconName = Ic.Check, Mini = false, Fields = [("cid", Guid.CreateVersion7().ToString("D")), ("next", _here)] });
        }
        if (_canWrite) pill.Add(new LinkButton(_here + "/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit });
        if (_canWrite && item.State == "open")
        {
            pill.Add(new LinkButton("/items/bulk/move?id=" + item.Id.ToString("D"), "bulk.move", ButtonKind.Quiet) { IconName = Ic.Calendar });
            if (item.Kind == "chore") pill.Add(new LinkButton(_here + "/later", "item.done_earlier", ButtonKind.Quiet) { IconName = Ic.Clock });
        }
        if (_canWrite && (item.Household || _v.Mine)) pill.Add(new LinkButton(_here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
        if (pill.Count > 0) page.Add(new ActionBar(null, null, [.. pill]) { Pill = true });
    }

    /// <summary>The kind and the state as two tags at the right of the title (the owner's mockup).</summary>
    private sealed class Tags(ItemView v) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("panel-chips"u8);
            ItemCells.KindBadge(ref h, v.Item);
            ItemsPage.State(ref h, v.Item, v.Today);
            h.Close(Tag.Div);
        }
    }

    /// <summary>One line under the title: the kind, the area and whose it is, and when it is due or how late it is ("Project · Household · Due Fri, 18 Dec").</summary>
    private sealed class Head(ItemView v) : IComponent
    {
        public void Write(ref Html h)
        {
            var i = v.Item;
            h.Open(Tag.P); h.Class("muted"u8); h.Class("day-line"u8);
            h.T(ItemCells.KindKey(i));
            if (i.AreaName is { } area) { h.Text(" · "); h.Text(area); }
            h.Text(" · "); h.T(Bits.Whose(i.Household));
            if (v.LateDays > 0) { h.Text(" · "); h.Open(Tag.Span); h.Class("late-text"u8); h.Plural("row.late", v.LateDays); h.Close(Tag.Span); }
            else if (v.Due is { } d && d == v.Today) { h.Text(" · "); h.T("item.due_today"); }
            else if (v.Due is { } d2) { h.Text(" · "); h.T("item.due_on"); h.Text(" "); h.ShortDate(d2); }
            if (i.Time is { } at) { h.Text(", "); Bits.Time(ref h, at); }
            if (i.Paused) { h.Text(" · "); h.T("item.paused"); }
            h.Close(Tag.P);
        }
    }

    /// <summary>The facts as label and value rows: the kind, area, who, the day, the size, how it comes back, the progress (a checklist, a project) or the numbers (a chore only), the note.</summary>
    private sealed class Details(ItemView v) : IComponent
    {
        private static void Row(ref Html h, string key) { h.Open(Tag.Dt); h.T(key); h.Close(Tag.Dt); h.Open(Tag.Dd); }

        public void Write(ref Html h)
        {
            var i = v.Item;
            h.Open(Tag.Dl); h.Class("facts"u8);
            Row(ref h, "items.col.kind"); h.T(ItemCells.KindKey(i)); h.Close(Tag.Dd);
            if (i.Kind == "chore") { Row(ref h, "item.comes_back"); ItemCells.Progress(ref h, i); h.Close(Tag.Dd); }
            if (i.AreaName is { } area) { Row(ref h, "items.col.area"); h.Text(area); h.Close(Tag.Dd); }
            Row(ref h, "items.col.whose"); ItemCells.Who(ref h, i); h.Close(Tag.Dd);
            if (v.Rota.Length > 0) { Row(ref h, "item.who.rota"); for (var k = 0; k < v.Rota.Length; k++) { if (k > 0) h.Text(", "); h.Text(v.Rota[k].Name ?? ""); } h.Close(Tag.Dd); }
            if (v.Due is { } due) { Row(ref h, "items.col.due"); h.ShortDate(due); if (i.Time is { } at) { h.Text(", "); Bits.Time(ref h, at); } h.Close(Tag.Dd); }
            if (i.Minutes is { } min) { Row(ref h, "panel.size"); h.T("panel.minutes", [("n", min)]); h.Close(Tag.Dd); }
            if (i.Kind is "list" or "project")
            {
                var total = v.Lines.Length;
                var done = 0;
                foreach (var l in v.Lines) if (l.State == "done") done++;
                Row(ref h, "panel.progress");
                if (total > 0) { new Meter(done, total) { Bare = true, LabelKey = "panel.progress", Text = "" }.Write(ref h); h.Open(Tag.Span); h.Class("muted small"u8); h.Text(" "); h.T("kind.n_of", [("n", done), ("of", total)]); h.Close(Tag.Span); }
                else h.Text("–");
                h.Close(Tag.Dd);
            }
            if (i.Kind == "chore")
            {
                Row(ref h, "item.last_done");
                if (v.Last is { } last) { var ago = v.Today.DayNumber - last.DoneOn.DayNumber; if (ago <= 0) h.T("item.today"); else if (ago == 1) h.T("item.yesterday"); else h.Plural("item.ago", ago); }
                else h.T("item.never");
                h.Close(Tag.Dd);
                Row(ref h, "item.usual_gap"); if (v.UsualGap is { } g) h.Plural("item.days", (int)Math.Round(g, MidpointRounding.AwayFromZero)); else h.Text("–"); h.Close(Tag.Dd);
                Row(ref h, "item.last_30"); h.Plural("item.times", v.Last30); h.Close(Tag.Dd);
            }
            if (v.Note.Length > 0) { Row(ref h, "form.note"); h.Text(v.Note); h.Close(Tag.Dd); }
            h.Close(Tag.Dl);
        }
    }

    /// <summary>
    /// The people: who it is given to, who takes turns (with how often each did it, whose turn is next, who is away), who a private item is shared with. A round mark with the initial, the name, and a word at the right (never a colour for a person).
    /// </summary>
    private sealed class PeopleRows(ItemView v) : IComponent
    {
        private static void Person(ref Html h, string name, Action<Html>? note, string? noteKey)
        {
            h.Open(Tag.Li); h.Class("person-row"u8);
            new Avatar(name).Write(ref h);
            h.Open(Tag.Span); h.Class("person-name"u8); h.Text(name); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("muted small"u8); if (noteKey is not null) h.T(noteKey);
            h.Close(Tag.Span);
            h.Close(Tag.Li);
        }

        public void Write(ref Html h)
        {
            var i = v.Item;
            h.Open(Tag.Ul); h.Class("person-list"u8);
            if (v.Rota.Length > 0)
                foreach (var s in v.Rota)
                {
                    h.Open(Tag.Li); h.Class("person-row"u8);
                    new Avatar(s.Name ?? "").Write(ref h);
                    h.Open(Tag.Span); h.Class("person-name"u8); h.Text(s.Name ?? ""); h.Close(Tag.Span);
                    h.Open(Tag.Span); h.Class("muted small"u8); h.Plural("item.times", s.Times);
                    if (Array.IndexOf(v.AwayToday, s.User) >= 0) { h.Text(" · "); h.T("item.who.away"); }
                    if (v.Next is { } next && next.User == s.User) { h.Text(" · "); h.T("item.who.next"); }
                    h.Close(Tag.Span);
                    h.Close(Tag.Li);
                }
            else if (i.AssigneeName is { } name) Person(ref h, name, null, "item.who.given");
            else { h.Open(Tag.Li); h.Class("person-row"u8); h.Open(Tag.Span); h.Class("muted"u8); h.T(Bits.Whose(i.Household)); h.Close(Tag.Span); h.Close(Tag.Li); }
            foreach (var p in v.Shared) Person(ref h, p.Name, null, "item.who.shared_short");
            h.Close(Tag.Ul);
        }
    }

    /// <summary>The steps of a project as a numbered table (when, size, state): only the next open step is "Next", the others are grey "After"; a done step says when. The arrows and the removal stand at the end of the row.</summary>
    private sealed class StepsTable(ItemView v, bool canWrite, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            if (v.Lines.Length == 0) { h.Open(Tag.P); h.Class("muted small"u8); h.T("lines.empty.project"); h.Close(Tag.P); return; }
            var action = "/items/" + v.Item.Id.ToString("D") + "/lines";
            h.Open(Tag.Div); h.Class("table-wrap"u8);
            h.Open(Tag.Table); h.Class("lines-table steps-table"u8);
            h.Open(Tag.Thead); h.Open(Tag.Tr);
            foreach (var k in new[] { "lines.col.nr", "lines.col.step", "lines.col.size", "lines.col.when", "items.col.state" }) { h.Open(Tag.Th); h.Set(Attr.Scope, "col"); h.T(k); h.Close(Tag.Th); }
            h.Open(Tag.Th); h.Close(Tag.Th);
            h.Close(Tag.Tr); h.Close(Tag.Thead);
            h.Open(Tag.Tbody);
            var nextShown = false;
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
                else if (done && line.CompletionId is { } cid) TickButton.Write(ref h, "", true, "row.untick", "/completions/" + cid.ToString("D") + "/remove", title, [("next", here)]);
                else TickButton.Write(ref h, "/items/" + line.Id.ToString("D") + "/done", done, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", here)]);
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
                    if (k > 0) PostButton.Write(ref h, action, "lines.up", ButtonKind.Quiet, "up", true, ("do", "up"), ("line", line.Id.ToString("D")), ("next", here));
                    if (k < v.Lines.Length - 1) PostButton.Write(ref h, action, "lines.down", ButtonKind.Quiet, "down", true, ("do", "down"), ("line", line.Id.ToString("D")), ("next", here));
                    PostButton.Write(ref h, action, "lines.remove", ButtonKind.Quiet, Ic.Trash, true, ("do", "delete"), ("line", line.Id.ToString("D")), ("next", here));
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
                h.Open(Tag.Td); h.ShortDate(k.DoneOn); if (k.Source == "tap") { h.Text(", "); h.Clock(k.DoneAt); } h.Close(Tag.Td);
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
            [], [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("later.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]));
    }
}

/// <summary>Deleting an item asks first, saying how many completions go with it; the post names the version the page showed.</summary>
[Page("/items/{id:guid}/delete", "items.write")]
public sealed class ItemDeletePage(ReadItem read, DeleteItem delete) : Page
{
    private ItemView _v = default!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
    }

    public override void Define(PageBody page)
    {
        var back = "/items/" + _v.Item.Id.ToString("D");
        page.TitleOf(_v.Item.Title).AddDialog(new DialogCard("delete.title", back,
            [new El(Tag.P, new Say("delete.text", ("title", _v.Item.Title), ("n", _v.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)))),
             new Form(back + "/delete", new HiddenField("version", _v.Item.Version.ToString(System.Globalization.CultureInfo.InvariantCulture))) { Id = "delete-form", Layout = "" }],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.delete", ButtonKind.Danger) { FormId = "delete-form", IconName = Ic.Trash }]));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var version = int.TryParse(form.Get("version"), out var v) ? v : 0;
        var result = await c.Run(delete, new ItemVersion(c.RouteGuid("id") ?? Guid.Empty, version));
        return result.Ok ? PageResult.Redirect("/items", "hint.deleted") : result.Error!.Kind == ErrorKind.Conflict ? PageResult.Again(result.Error!) : PageResult.From(result.Error!);
    }
}
