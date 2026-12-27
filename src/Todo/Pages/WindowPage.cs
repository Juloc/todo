using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// One task as a window over its list (<c>/items/{id}/window?from=</c>, opened by the row; without script the page itself): the acts Erledigt (or "Wieder offen"), Verschieben and Löschen above, the title and the note as fields that
/// save themselves (<see cref="ChangeFact"/>), the steps with a field for one more, the facts, each a key to its choice (<c>&amp;pick=</c>: one card at the window's own address, one press chooses), and "Alle Angaben" for the item's own page. An act leads back to the list it came from; everything else is answered with a card again.
/// </summary>
// PERF-04: the item, the people and, for a choice of area or label, that list
[Budget(Calls = 4, Trips = 5)]
[Page("/items/{id:guid}/window", "items.read", MaxBody = 32768)]
public sealed class WindowPage(ReadItem read, ListPeople people, ListAreas areas, ListLabels labels, AddLine add, TickLine tick, DeleteLine delete, Complete complete, RemoveCompletion remove, ChangeFact change,
    SetAreaOfItems setArea, AssignItems assign, SetItemLabels setLabels, TextCatalog texts) : Page
{
    private const string DoneId = "win-done", DeleteId = "win-delete";

    private ItemView _v = default!;
    private PersonRow[] _people = [];
    private bool _canWrite;
    private bool _added;          // a step was just added: the cursor stands in the field again
    private Error? _problem;      // a change that was refused: the card says why
    private string _pick = "";    // the choice the card shows (day, date, time, clock, repeat, area, person, label); "": the window
    private AreaRow[] _areas = [];
    private LabelRow[] _labels = [];
    private TextSet _texts = default!;
    private static readonly string[] Picks = ["day", "date", "time", "clock", "repeat", "area", "person", "label"];
    private static readonly string[] Times = ["07:00", "08:00", "09:00", "10:00", "12:00", "14:00", "16:00", "18:00", "20:00"];
    private string _from = "/";
    private string _here = "";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, id);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
        var who = await c.Run(people, new None());
        if (!who.Ok) { c.Fail(who.Error!); return; }
        _people = who.Value;
        _from = Back.Path(c.Query("from"), "/");
        _here = "/items/" + id.ToString("D") + "/window?from=" + Uri.EscapeDataString(_from);
        _texts = texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage);
        var pick = c.Query("pick") ?? "";
        _pick = Array.IndexOf(Picks, pick) >= 0 && May(pick) ? pick : "";
        if (_pick == "area")
        {
            var a = await c.Run(areas, new None());
            if (!a.Ok) { c.Fail(a.Error!); return; }
            _areas = a.Value;
        }
        if (_pick == "label")
        {
            var found = await c.Run(labels, new None());
            if (!found.Ok) { c.Fail(found.Error!); return; }
            _labels = found.Value;
        }
    }

    /// <summary>Whether this choice is offered: with the right to write, on an open task of its own (no step); a project does not repeat, and only the owner files a private item.</summary>
    private bool May(string pick) => _canWrite && _v.Item.State == "open" && _v.Parent is null
        && !(pick == "repeat" && _v.Item.Holds == "project") && !(pick == "area" && !_v.Item.Household && !_v.Mine);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("items.write")) return PageResult.From(Error.Forbidden("forbidden", "You may not change this."));
        var parent = c.RouteGuid("id") ?? Guid.Empty;
        await Load(c);      // a post runs without it: the item, its lines and the way back
        if (_v is null) return PageResult.From(Error.NotFound());
        var act = form.Get("do");
        var line = Guid.TryParse(form.Get("line"), out var l) ? l : Guid.Empty;
        // a line or step of THIS item only: the services find it through its parent's visibility
        if (act is not ("add" or "title" or "note" or "set") && !_v.Lines.Any(x => x.Id == line)) return PageResult.From(Error.NotFound());
        Error? wrong = act switch
        {
            "set" => await SetAsync(c, form),
            "title" or "note" => (await c.Run(change, new FactInput(parent, act, form.Get("value")))).Error,
            "add" => (await c.Run(add, new LineInput(parent, form.Get("title")))).Error,
            "tick" => (await c.Run(tick, new TickLineInput(line, true))).Error,
            "untick" => (await c.Run(tick, new TickLineInput(line, false))).Error,
            "delete" => (await c.Run(delete, line)).Error,
            "step" => Guid.TryParse(form.Get("cid"), out var cid) && cid != Guid.Empty ? (await c.Run(complete, new CompleteInput(line, cid, null))).Error : Error.Invalid("invalid", "The completion needs its id."),
            "unstep" => _v.Lines.First(x => x.Id == line).CompletionId is { } done ? (await c.Run(remove, done)).Error : null,
            _ => Error.Invalid("invalid", "Unknown step."),
        };
        // a field that saves itself takes a redirect as "saved"
        if (wrong is null && act is "title" or "note") return PageResult.Redirect(_here);
        if (wrong is { Kind: ErrorKind.NotFound or ErrorKind.Forbidden }) return PageResult.From(wrong);
        await Load(c);
        // a choice taken leads back to the window; labels are several, so their card stays
        if (wrong is null && act == "set" && _pick != "label") _pick = "";
        _problem = wrong;
        _added = wrong is null && act == "add";
        return PageResult.Render(wrong is null ? 200 : wrong.Kind == ErrorKind.Conflict ? 409 : 422);
    }

    /// <summary>One choice taken: only a value the card offered counts (the date and the time fields are checked by the service).</summary>
    private async ValueTask<Error?> SetAsync(PageContext c, FormData form)
    {
        if (_pick.Length == 0) return Error.Invalid("invalid", "There is no such choice here.");
        var id = _v.Item.Id;
        var value = _pick is "date" or "clock" ? form.Get("value") : CheckList.ReadOne(form, "value", Rows());
        if (value is null) return new Error(ErrorKind.Invalid, "invalid", "That was not offered.", new Dictionary<string, string> { ["value"] = Validator.NotValid });
        Guid? chosen = Guid.TryParse(value, out var g) ? g : null;
        switch (_pick)
        {
            case "day" or "date": return (await c.Run(change, new FactInput(id, "day", value))).Error;
            case "time" or "clock": return (await c.Run(change, new FactInput(id, "time", value))).Error;
            case "repeat": return value == "keep" ? null : (await c.Run(change, new FactInput(id, "repeat", value))).Error;
            case "area": return Taken(await c.Run(setArea, new BulkInput([id], chosen)));
            case "person": return Taken(await c.Run(assign, new BulkInput([id], chosen)));
            default:
                var on = (_v.Labels ?? []).Select(x => x.LabelId).ToList();
                if (chosen is not { } label) on.Clear();
                else if (!on.Remove(label)) on.Add(label);
                return (await c.Run(setLabels, new ItemLabelsInput(id, [.. on]))).Error;
        }

        // the bulk services leave alone what may not be changed: say so
        static Error? Taken(Result<BulkResult> r) => r.Error ?? (r.Value.Changed == 0 ? Error.Invalid("invalid", "That cannot be changed here.") : null);
    }

    /// <summary>The rows of the choice on the card, the current value on: what <see cref="Define"/> writes and <see cref="SetAsync"/> accepts.</summary>
    private CheckRow[] Rows()
    {
        var i = _v.Item;
        var rows = new List<CheckRow>();
        switch (_pick)
        {
            case "day":
            {
                var today = _v.Today;
                var current = _v.Due ?? i.DueOn;
                var marked = false;
                void Day(DateOnly d, string key)
                {
                    var on = !marked && d == current;
                    marked |= on;
                    rows.Add(new(Days.Text(d), key, on));
                }
                Day(today, "fmt.today");
                Day(today.AddDays(1), "fmt.tomorrow");
                for (var n = 2; n <= 6; n++) Day(today.AddDays(n), "fmt.weekday_long." + (((int)today.AddDays(n).DayOfWeek + 6) % 7 + 1).ToString(CultureInfo.InvariantCulture));
                Day(today.AddDays(7), "win.in_week");
                Day(today.AddMonths(1), "win.in_month");
                if (i.Rule is null) rows.Add(new("", "win.no_day", current is null));
                break;
            }
            case "time":
            {
                var now = i.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
                if (now.Length > 0 && Array.IndexOf(Times, now) < 0) rows.Add(new(now, null, true, now));
                rows.Add(new("", "win.no_time", now.Length == 0));
                foreach (var t in Times) rows.Add(new(t, null, t == now, t));
                break;
            }
            case "repeat":
            {
                var now = i.Rule is null ? "once" : i.Rule.Kind == "every" ? i.Rule.N.ToString(CultureInfo.InvariantCulture) + "-" + i.Rule.Unit : "keep";
                if (Array.IndexOf(FactInput.Repeats, now) < 0) { rows.Add(new("keep", null, true, Bits.RuleWords(_texts, i.Rule))); now = "keep"; }
                string[] keys = ["rule.once", "rule.every.day.one", "rule.every.week.one", "win.two_weeks", "rule.every.month.one", "rule.every.year"];
                for (var k = 0; k < keys.Length; k++) rows.Add(new(FactInput.Repeats[k], keys[k], FactInput.Repeats[k] == now));
                break;
            }
            case "area":
                rows.Add(new("", "win.none", _v.AreaId is null));
                foreach (var a in _areas.Where(a => a.Household || !i.Household)) rows.Add(new(a.Id.ToString("D"), null, a.Id == _v.AreaId, a.Name));
                break;
            case "person":
                rows.Add(new("", i.Household ? "row.household" : "form.assignee.nobody", i.AssigneeId is null && _v.Rota.Length == 0));
                foreach (var p in _people.Where(p => i.Household || p.Id == _v.Owner || _v.Shared.Any(s => s.Id == p.Id))) rows.Add(new(p.Id.ToString("D"), null, p.Id == i.AssigneeId, p.Name));
                break;
            case "label":
                var has = (_v.Labels ?? []).Select(x => x.LabelId).ToHashSet();
                rows.Add(new("", "win.no_label", has.Count == 0));
                foreach (var label in _labels) rows.Add(new(label.Id.ToString("D"), null, has.Contains(label.Id), label.Name));
                break;
        }
        return [.. rows];
    }

    /// <summary>The card of one choice, at the window's own address; its cross leads back to the window.</summary>
    private void Choice(PageBody page)
    {
        var key = _pick switch { "day" or "date" => "items.col.due", "time" or "clock" => "items.col.time", "repeat" => "win.f.repeat", "area" => "items.col.area", "person" => "items.col.whose", _ => "win.f.label" };
        var action = _here + "&pick=" + _pick;
        var body = new List<IComponent>();
        if (_problem is { } problem) body.Add(new Problem(problem));
        if (_pick is "date" or "clock")
        {
            var date = _pick == "date";
            var now = date ? (_v.Due ?? _v.Item.DueOn) is { } d ? Days.Text(d) : "" : _v.Item.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
            body.Add(new Form(action, new HiddenField("do", "set"), new FormControl("value", date ? "form.day.pick" : key, Form, date ? ControlKind.Date : ControlKind.Time, start: now),
                new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check }) { Id = "win-pick", Layout = "stack" });
        }
        else body.Add(new Form(action, new HiddenField("do", "set"), new CheckList("value", key, FormState.Empty, Rows()) { AtOnce = true }) { Id = "win-pick", Layout = "" });
        var other = _pick switch
        {
            "day" => new LinkButton(_here + "&pick=date", "win.other_date", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true },
            "time" => new LinkButton(_here + "&pick=clock", "win.other_time", ButtonKind.Quiet) { IconName = Ic.Clock, Dialog = true },
            "repeat" => new LinkButton("/items/" + _v.Item.Id.ToString("D") + "/edit?from=" + Uri.EscapeDataString(_here), "win.other_rule", ButtonKind.Quiet) { IconName = Ic.Sliders, Dialog = true },
            _ => null,
        };
        if (other is not null) body.Add(new El(Tag.P, other));
        page.Title(key).Place(_from.Split('?', '#')[0]).AddDialog(new DialogCard(key, _here, [.. body], [], [], 'm') { AsSheet = true, CrossGoesBack = true });
        page.TitleOf(_v.Item.Title);
    }

    public override void Define(PageBody page)
    {
        if (_pick.Length > 0) { Choice(page); return; }
        var item = _v.Item;
        var id = item.Id.ToString("D");
        var back = _from + (_from.Contains('#') ? "" : "#item-" + id);
        var open = item.State == "open";
        var step = _v.Parent is not null;
        var body = new List<IComponent>();
        var acts = new List<IComponent>();
        IComponent? last = null;
        if (_problem is { } problem) body.Add(new Problem(problem));
        if (_canWrite)
        {
            // the forms of the keys stand in the body, without a button of their own (the keys name them)
            var next = _v.Lines.FirstOrDefault(x => x.State != "done");
            if (open && (item.Holds != "project" || next is not null))
            {
                var target = item.Holds == "project" ? next!.Id.ToString("D") : id;
                body.Add(new Form("/items/" + target + "/done", new HiddenField("cid", Guid.CreateVersion7().ToString("D")), new HiddenField("next", item.Holds == "project" ? _from : back)) { Id = DoneId, Layout = "" });
                acts.Add(new Button("bulk.done", ButtonKind.Primary) { FormId = DoneId, IconName = Ic.Check });
            }
            else if (!open && _v.History.FirstOrDefault(k => k.ItemId == item.Id) is { } done)
            {
                body.Add(new Form("/completions/" + done.Id.ToString("D") + "/remove", new HiddenField("next", back)) { Id = DoneId, Layout = "" });
                acts.Add(new Button("win.reopen", ButtonKind.Primary) { FormId = DoneId, IconName = Ic.Check });
            }
            // what one does with a task that lies late: today, later (a week), put away
            if (open && !step && _v.LateDays > 0)
            {
                if (item.Rule is null) Move("win-today", _v.Today, "win.today", "sun");
                Move("win-later", _v.Today.AddDays(7), "win.later", Ic.Clock);
                if (item.Household || _v.Mine)
                {
                    body.Add(new Form("/items/" + id + "/archive", new HiddenField("next", back)) { Id = "win-archive", Layout = "" });
                    acts.Add(new Button("win.archive", ButtonKind.Quiet) { FormId = "win-archive", IconName = "archive" });
                }
                void Move(string form, DateOnly day, string key, string icon)
                {
                    body.Add(new Form("/items/bulk", new HiddenField("do", "move"), new HiddenField("id", id), new HiddenField("day", Days.Text(day)), new HiddenField("next", back)) { Id = form, Layout = "" });
                    acts.Add(new Button(key, ButtonKind.Quiet) { FormId = form, IconName = icon });
                }
            }
            if (open && !step && _v.LateDays == 0) acts.Add(new LinkButton(_here + "&pick=day", "bulk.move", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true });
            // into the bin without a version (a change in the window raises it), with the list's Undo
            Form? gone = null;
            if (_v.Parent is { } under) gone = new Form("/items/" + under.ToString("D") + "/lines", new HiddenField("do", "delete"), new HiddenField("line", id), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            else if (item.Household || _v.Mine) gone = new Form("/items/bulk", new HiddenField("do", "delete"), new HiddenField("id", id), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            if (gone is not null) { body.Add(gone); last = new Button("common.delete", ButtonKind.QuietDanger) { FormId = DeleteId, IconName = Ic.Trash }; }
        }
        var words = _canWrite && open && !step;
        var main = new List<IComponent>();
        if (!words)
        {
            main.Add(new El(Tag.H2, new Text(item.Title)).Class("section-title"));
            if (_v.Note.Length > 0) main.Add(new El(Tag.P, new Text(_v.Note)));
        }
        var adds = _canWrite && !step;
        if (!step && (adds || _v.Lines.Length > 0))
        {
            main.Add(TaskSheet.Heading("lines.steps"));
            if (_v.Lines.Length > 0) main.Add(TaskSheet.Steps([.. _v.Lines.Select(l => Step(l, item.Holds == "project"))]));
            if (adds) main.Add(TaskSheet.NewStep(_here, "title", "win.new_step", 200, _added, ("do", "add")));
        }
        var sheet = new TaskSheet(main, Facts())
        {
            Acts = acts,
            LastAct = last,
            Title = words ? new TaskWords(_here, "value", item.Title, "win.title_field", 200) { Fields = [("do", "title")] } : null,
            Note = words ? new TaskWords(_here, "value", _v.Note, "win.note_field", 2000) { Fields = [("do", "note")] } : null,
        };
        // opened to be read: the field for a step does not take the focus by itself (the fields that save themselves say so on their own)
        body.Add(words ? sheet : new El(Tag.Div, sheet).Set(Attr.Data("rest"), ""));
        page.Title("win.head").Place(_from.Split('?', '#')[0]).AddDialog(new DialogCard("win.head", _from, [.. body], [], [], 'm') { AsSheet = true });
        page.TitleOf(item.Title);
    }

    /// <summary>The facts, each a key to its change (without write right, on a closed item or on a step nothing to press), and last the way to the item's own page.</summary>
    private TaskFact[] Facts()
    {
        var i = _v.Item;
        var id = i.Id.ToString("D");
        string? To(string pick) => May(pick) ? _here + "&pick=" + pick : null;
        var due = _v.Due ?? i.DueOn;
        List<TaskFact> facts =
        [
            new(Ic.Calendar, "items.col.due", GBits.Words((ref Html h) => h.Text(DayWords(h.Texts, due))), To("day")) { Danger = i.State == "open" && due < _v.Today },
            new(Ic.Clock, "items.col.time", GBits.Words((ref Html h) => { if (i.Time is { } t) Bits.Time(ref h, t); else h.Text("–"); }), To("time")),
            new(Ic.Refresh, "win.f.repeat", GBits.Words((ref Html h) => Bits.Rule(ref h, i.Rule)), To("repeat")),
            new(Ic.Folder, "items.col.area", new Text(i.AreaName ?? "–"), To("area")),
            new(Ic.User, "items.col.whose", GBits.Words(Whom), To("person")),
            new(Ic.Bookmark, "win.f.label", GBits.Words((ref Html h) => h.Text(_v.Labels is { Length: > 0 } ls ? string.Join(", ", ls.Select(x => x.Name)) : "–")), To("label")),
        ];
        // the item's own page: its history, who it is shared with, importance and size, and the full form
        facts.Add(new(Ic.Sliders, "win.all", new Text(""), "/items/" + id + "?from=" + Uri.EscapeDataString(_from)) { Dialog = false });
        return [.. facts];
    }

    /// <summary>Who it is for, by name: the turns of a rotation, the one it is given to, "Haushalt" for nobody's, else a private item's owner.</summary>
    private void Whom(ref Html h)
    {
        var i = _v.Item;
        if (_v.Rota.Length > 0) ItemCells.WhoText(ref h, _v);
        else if (i.AssigneeName is { } name) h.Text(name);
        else if (i.Household) h.T("row.household");
        else h.Text(Array.Find(_people, p => p.Id == _v.Owner)?.Name ?? "–");
    }

    /// <summary>"Heute, 24. Dez", "Montag, 28. Dez" within the week, then the date as a list writes it; "Ohne Tag" without one.</summary>
    private string DayWords(TextSet texts, DateOnly? day)
    {
        if (day is not { } d) return PlainText.Of(texts, "win.no_day");
        Span<char> b = stackalloc char[Format.BufferSize];
        var date = new string(b[..Format.Column(b, d, texts.Format)]);
        var n = d.DayNumber - _v.Today.DayNumber;
        if (n is < -1 or > 6) return date;
        var name = n switch { -1 => "fmt.yesterday", 0 => "fmt.today", 1 => "fmt.tomorrow", _ => "fmt.weekday_long." + (((int)d.DayOfWeek + 6) % 7 + 1).ToString(CultureInfo.InvariantCulture) };
        var comma = date.IndexOf(", ", StringComparison.Ordinal);
        return PlainText.Of(texts, name) + ", " + (comma < 0 ? date : date[(comma + 2)..]);
    }

    /// <summary>A line of the checklist or a step of the project with its tick (a line's tick is its state, a step's a completion); every act posts to the window itself.</summary>
    private TaskStep Step(LineRow line, bool project)
    {
        var done = line.State == "done";
        if (!_canWrite) return new TaskStep(line.Title, done);
        var id = line.Id.ToString("D");
        return new TaskStep(line.Title, done, _here, done ? "row.untick" : "row.tick")
        {
            Fields = project
                ? done ? [("do", "unstep"), ("line", id)] : [("do", "step"), ("line", id), ("cid", Guid.CreateVersion7().ToString("D"))]
                : [("do", done ? "untick" : "tick"), ("line", id)],
            Drop = new PostButton(_here, "lines.remove") { Kind = ButtonKind.Quiet, IconName = Ic.X, IconOnly = true, Fields = [("do", "delete"), ("line", id)] },
        };
    }

    /// <summary>Why a change was refused, in the words of its code: nothing is refused silently.</summary>
    private sealed class Problem(Error error) : IComponent
    {
        public void Write(ref Html h)
        {
            var key = error.Fields is { Count: > 0 } f ? "form.error." + f.Values.First() : "err." + error.Code;
            new Notice("warn", new T(h.Texts.Has(key) ? key : "form.error.invalid")).Write(ref h);
        }
    }
}
