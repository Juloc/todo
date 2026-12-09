using Base.Core;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// One item (B2 chore page): what it is, how it comes back and whether it is late; three labelled values (last done, usual gap, last 30 days); the year as week squares with its
/// explanation and a legend per person; the history with a removal per row; "Done today" and "Done earlier". One service call (one batch of three statements).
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
        page.TitleOf(item.Title).Back("/").Layout("narrow stack");
        if (_canWrite) page.Action(new LinkButton(_here + "/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true });
        page.Add(new Head(_v));
        page.Add(new Values(_v));
        if (item.Holds is { } holds)
        {
            var add = new Form(_here + "/lines",
                new FormControl("title", holds == "project" ? "lines.new_step" : "lines.new_line", Form, maxLength: 200).Required().Hints("off"),
                new HiddenField("do", "add"), new HiddenField("next", _here),
                new Button("lines.add", ButtonKind.Tonal) { IconName = Ic.Plus }) { Id = "line-form", Layout = "capture-form" };
            page.Add(new Card(holds == "project" ? "lines.steps" : "lines.checklist", _canWrite ? [new Lines(_v, _canWrite, _here), add] : [new Lines(_v, _canWrite, _here)]));
        }
        page.Add(new Card("item.who", new WhoRows(_v)));
        if (item.Rule is not null || _v.Total > 0)
            page.Add(new El(Tag.Section, new El(Tag.H2, new T("year.title")).Class("section-title"), new El(Tag.P, new T("year.text")).Class("muted").Class("small"),
                new WeekSquares(_v.Weeks, _v.Legend)).Class("stack").Class("s"));
        if (_ai)
        {
            var helps = new List<IComponent>(2);
            if (item.Rule is null && item.Holds != "checklist") helps.Add(new LinkButton(_here + "/steps-ai", "tai.steps.link", ButtonKind.Tonal) { IconName = Ic.Star });
            if (item.AreaName is null || item.Minutes is null) helps.Add(new LinkButton(_here + "/fill-ai", "tai.fill.link", ButtonKind.Tonal) { IconName = Ic.Star });
            if (helps.Count > 0) page.Add(new El(Tag.Div, [.. helps]).Class("item-actions"));
        }
        if (_v.People.Length > 0) page.Add(new Card("item.who_did", new PerPerson(_v.People)));
        page.Add(new Card("item.history", _v.History.Length == 0 ? new EmptyState(Ic.Clock, "item.history.empty", null) : new History(_v.History, _canWrite, _here)));
        // the actions of the item are one pill at the bottom (UI-25): done today, done earlier, and delete (only the owner deletes a private item, the service says so too; a household item any adult)
        List<IComponent> pill = [];
        if (_canWrite && item.State == "open")
        {
            pill.Add(new PostButton(_here + "/done", "item.done_today") { Kind = ButtonKind.Primary, IconName = Ic.Check, Mini = false, Fields = [("cid", Guid.CreateVersion7().ToString("D")), ("next", _here)] });
            pill.Add(new LinkButton(_here + "/later", "item.done_earlier", ButtonKind.Quiet) { IconName = Ic.Clock, IconOnly = true });
        }
        if (_canWrite && (item.Household || _v.Mine)) pill.Add(new LinkButton(_here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, IconOnly = true });
        if (pill.Count > 0) page.Add(new ActionBar(null, null, [.. pill]) { Pill = true });
    }

    /// <summary>"Chore · Bathroom · household", how it comes back, and whether it is late or when it is due.</summary>
    private sealed class Head(ItemView v) : IComponent
    {
        public void Write(ref Html h)
        {
            var i = v.Item;
            h.Open(Tag.Div); h.Class("item-head"u8);
            h.Open(Tag.P); h.Class("muted small"u8);
            h.T(i.Holds == "project" ? "item.kind.project" : i.Rule is null ? "item.kind.task" : "item.kind.chore");
            if (i.Holds == "checklist") { h.Text(" · "); h.T("item.kind.checklist"); }
            if (i.AreaName is { } area) { h.Text(" · "); h.Text(area); }
            h.Text(" · "); h.T(Bits.Whose(i.Household));
            h.Close(Tag.P);
            h.Open(Tag.P);
            if (i.Rule is not null) { h.T("item.comes_back"); h.Text(" "); h.Open(Tag.Strong); Bits.Rule(ref h, i.Rule); h.Close(Tag.Strong); }
            else h.T(i.State == "done" ? "item.done" : "rule.once");
            if (v.LateDays > 0) { h.Text(" · "); h.Open(Tag.Span); h.Class("late-text"u8); h.Plural("row.late", v.LateDays); h.Close(Tag.Span); }
            else if (v.Due is { } d && d == v.Today) { h.Text(" · "); h.T("item.due_today"); }
            else if (v.Due is { } d2) { h.Text(" · "); h.T("item.due_on"); h.Text(" "); h.ShortDate(d2); }
            if (i.Time is { } at) { h.Text(" · "); h.Open(Tag.Strong); Bits.Time(ref h, at); h.Close(Tag.Strong); }
            if (i.Paused) { h.Text(" · "); h.T("item.paused"); }
            h.Close(Tag.P);
            h.Close(Tag.Div);
        }
    }

    /// <summary>The three labelled values of B2.</summary>
    private sealed class Values(ItemView v) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Dl); h.Class("item-values"u8);
            h.Open(Tag.Div); h.Open(Tag.Dt); h.T("item.last_done"); h.Close(Tag.Dt); h.Open(Tag.Dd);
            if (v.Last is { } last) { var ago = v.Today.DayNumber - last.DoneOn.DayNumber; if (ago <= 0) h.T("item.today"); else if (ago == 1) h.T("item.yesterday"); else h.Plural("item.ago", ago); }
            else h.T("item.never");
            h.Close(Tag.Dd); h.Close(Tag.Div);
            h.Open(Tag.Div); h.Open(Tag.Dt); h.T("item.usual_gap"); h.Close(Tag.Dt); h.Open(Tag.Dd);
            if (v.UsualGap is { } g) h.Plural("item.days", (int)Math.Round(g, MidpointRounding.AwayFromZero)); else h.Text("–");
            h.Close(Tag.Dd); h.Close(Tag.Div);
            h.Open(Tag.Div); h.Open(Tag.Dt); h.T("item.last_30"); h.Close(Tag.Dt); h.Open(Tag.Dd); h.Plural("item.times", v.Last30); h.Close(Tag.Dd); h.Close(Tag.Div);
            h.Close(Tag.Dl);
        }
    }

    /// <summary>
    /// Whose the item is and who it is for: household, or private (only mine, shared with these, or shared with me); given to a person, or the people who take turns with how often each did it,
    /// who is away today and whose turn is next.
    /// </summary>
    private sealed class WhoRows(ItemView v) : IComponent
    {
        public void Write(ref Html h)
        {
            var i = v.Item;
            h.Open(Tag.Ul); h.Class("list lines who-list"u8);
            Line(ref h, "item.who.whose");
            if (i.Household) h.T("item.who.household");
            else if (!v.Mine) h.T("item.who.shared_with_you");
            else if (v.Shared.Length == 0) h.T("item.who.private_only");
            else { h.T("item.who.shared"); h.Text(" "); Names(ref h, v.Shared); }
            EndLine(ref h);
            Line(ref h, "item.who.given");
            if (v.Rota.Length > 0) h.T("item.who.rota");
            else if (i.AssigneeName is { } name) h.Text(name);
            else h.T("item.who.nobody");
            EndLine(ref h);
            foreach (var s in v.Rota)
            {
                h.Open(Tag.Li); h.Class("row"u8);
                h.Open(Tag.Span); h.Class("g"u8);
                h.Open(Tag.Span); h.Class("rn"u8); h.Text(s.Name ?? ""); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rm"u8); h.Plural("item.times", s.Times);
                if (Array.IndexOf(v.AwayToday, s.User) >= 0) { h.Text(" · "); h.T("item.who.away"); }
                if (v.Next is { } next && next.User == s.User) { h.Text(" · "); h.T("item.who.next"); }
                h.Close(Tag.Span);
                h.Close(Tag.Span);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }

        private static void Line(ref Html h, string labelKey)
        {
            h.Open(Tag.Li); h.Class("row"u8);
            h.Open(Tag.Span); h.Class("g"u8);
            h.Open(Tag.Span); h.Class("rn"u8); h.T(labelKey); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("rm"u8);
        }

        private static void EndLine(ref Html h)
        {
            h.Close(Tag.Span); h.Close(Tag.Span); h.Close(Tag.Li);
        }

        private static void Names(ref Html h, PersonRow[] people)
        {
            for (var k = 0; k < people.Length; k++) { if (k > 0) h.Text(", "); h.Text(people[k].Name); }
        }
    }

    /// <summary>Who did it how often: per person the last 30 days and the last 12 months, most in the year first.</summary>
    private sealed class PerPerson(PersonCount[] people) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("list lines who-list"u8);
            foreach (var p in people)
            {
                h.Open(Tag.Li); h.Class("row"u8);
                h.Open(Tag.Span); h.Class("g"u8);
                h.Open(Tag.Span); h.Class("rn"u8); if (p.Name is { } name) h.Text(name); else h.T("year.gone"); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rm"u8); h.T("item.who_did.counts", ("a", p.Last30), ("b", p.Year)); h.Close(Tag.Span);
                h.Close(Tag.Span);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
    }

    /// <summary>The newest completions: the day, who, how it was entered, and a removal (into the trash, with undo).</summary>
    private sealed class History(CompletionRow[] rows, bool canWrite, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("history"u8);
            foreach (var k in rows)
            {
                h.Open(Tag.Li);
                h.Open(Tag.Span); h.Class("history-main"u8);
                h.Open(Tag.Span); h.Class("history-day"u8); h.ShortDate(k.DoneOn); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("muted small"u8);
                if (k.DoneByName is { } name) h.Text(name); else h.T("year.gone");
                if (k.Source == "later") { h.Text(" · "); h.T("row.entered"); }
                else if (k.DueOn is { } due && k.DoneOn > due) { h.Text(" · "); h.Plural("item.late_by", k.DoneOn.DayNumber - due.DayNumber); }
                h.Close(Tag.Span);
                h.Close(Tag.Span);
                if (canWrite) PostButton.Write(ref h, "/completions/", k.Id, "/remove", "item.remove", ButtonKind.Quiet, Ic.Trash, true, ("next", here));
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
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
