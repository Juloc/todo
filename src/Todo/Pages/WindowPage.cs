using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// One task as a window over its list (<c>/items/{id}/window?from=</c>, opened by the row; without script the page itself): the acts Erledigt (or "Wieder offen"), for a late task Heute and Ablegen, and Löschen above, the title (with its star) and the note as fields that
/// save themselves (<see cref="ChangeFact"/>), the steps with a field for one more, the facts, each a key to its choice (<c>&amp;pick=</c>: one card at the window's own address, one press chooses; the day on the base's calendar, the time on its clock), "Alle Angaben" for the complete form (<c>&amp;pick=all</c>, saved back to the window), and at the end, folded, what else there is to know (<see cref="TaskMore"/>). An act leads back to the list it came from; everything else is answered with a card again.
/// </summary>
// PERF-04: the item, the people and the AI's switch; for the complete form the areas and labels instead
[Budget(Calls = 4, Trips = 5)]
[Page("/items/{id:guid}/window", "items.read", MaxBody = 32768)]
public sealed class WindowPage(ReadItem read, ListPeople people, ListAreas areas, ListLabels labels, AddLine add, TickLine tick, DeleteLine delete, Complete complete, RemoveCompletion remove, ChangeFact change,
    SetAreaOfItems setArea, AssignItems assign, SetItemLabels setLabels, SaveItem save, SaveArea saveArea, SaveLabel saveLabel, SetImportant star, MoveStep moveStep, ReadAiChoice aiChoice, TextCatalog texts, Zones zones, TimeProvider time) : Page
{
    private const string DoneId = "win-done", DeleteId = "win-delete";

    private ItemView _v = default!;
    private PersonRow[] _people = [];
    private bool _canWrite;
    private bool _mayAreas;
    private bool _added;          // a step was just added: the cursor stands in the field again
    private Error? _problem;      // a change that was refused: the card says why
    private string _pick = "";    // the choice the card shows (day, time, repeat, area, person, label) or "all", the complete form; "": the window
    private Guid _me;
    private bool _ai, _aiOff;     // the AI can be used; it is set up but not switched on for this person
    private bool _saved;          // the complete form was just saved: the window says so
    private bool _moreOpen;       // an act inside the fold: it stays open
    private AreaRow[] _areas = [];
    private LabelRow[] _labels = [];
    private TextSet _texts = default!;
    private static readonly string[] Picks = ["day", "time", "repeat", "area", "person", "label", "all"];
    private string _from = "/";
    private string _here = "";

    public override ValueTask Load(PageContext c) => Load(c, null);

    private async ValueTask Load(PageContext c, string? asked)
    {
        _canWrite = c.Allows("items.write");
        _me = c.Caller?.UserId ?? Guid.Empty;
        _mayAreas = c.Allows("areas.write");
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
        var pick = asked ?? c.Query("pick") ?? "";
        _pick = Array.IndexOf(Picks, pick) >= 0 && May(pick) ? pick : "";
        if (_pick is "area" or "all")
        {
            var a = await c.Run(areas, new None());
            if (!a.Ok) { c.Fail(a.Error!); return; }
            _areas = a.Value;
        }
        if (_pick is "label" or "all")
        {
            var found = await c.Run(labels, new None());
            if (!found.Ok) { c.Fail(found.Error!); return; }
            _labels = found.Value;
        }
        // the AI's helps in the fold; a failure to ask is no failure of the window
        if (_pick.Length == 0 && _canWrite && _v.Item.State == "open" && _v.Parent is null && await c.Run(aiChoice, new None()) is { Ok: true } ai) (_ai, _aiOff) = (ai.Value.Available, ai.Value.Configured && !ai.Value.Available);
    }

    /// <summary>Whether this choice is offered: with the right to write, on an open task of its own (no step); a project does not repeat, and only the owner files a private item. The complete form is offered for a done task too.</summary>
    private bool May(string pick) => _canWrite && _v.Parent is null && (pick == "all"
        || (_v.Item.State == "open" && !(pick == "repeat" && _v.Item.Holds == "project") && !(pick == "area" && !_v.Item.Household && !_v.Mine)));

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("items.write")) return PageResult.From(Error.Forbidden("forbidden", "You may not change this."));
        var parent = c.RouteGuid("id") ?? Guid.Empty;
        await Load(c);      // a post runs without it: the item, its lines and the way back
        if (_v is null) return PageResult.From(Error.NotFound());
        var act = _pick == "all" ? "save" : form.Get("do");
        var line = Guid.TryParse(form.Get("line"), out var l) ? l : Guid.Empty;
        // a line or step of THIS item only: the services find it through its parent's visibility
        if (act is not ("add" or "title" or "note" or "set" or "save" or "new" or "star") && !_v.Lines.Any(x => x.Id == line)) return PageResult.From(Error.NotFound());
        if (act == "save")
        {
            // the complete form: it comes back to the window, and a wrong field shows the form again with what was typed
            if (await c.Run(save, ItemForm.Read(form, parent, int.TryParse(form.Get("version"), out var read1) ? read1 : 0, Days.Today(zones, c.Caller!, time))) is { Ok: false } no) return PageResult.From(no.Error!);
            if (ItemForm.ReadLabels(form) is { } ticked && await c.Run(setLabels, new ItemLabelsInput(parent, ticked)) is { Ok: false } bad) return PageResult.From(bad.Error!);
            _pick = "";
            await Load(c, "");
            _saved = true;
            return PageResult.Render(200);
        }
        Error? wrong = act switch
        {
            "set" => await SetAsync(c, form),
            "new" => await NewAsync(c, form),
            "star" => _canWrite && _v.Parent is null ? (await c.Run(star, new ImportantInput(parent, form.Get("on") == "1"))).Error : Error.NotFound(),
            "up" or "down" => (await c.Run(moveStep, new MoveStepInput(line, act == "up" ? -1 : 1))).Error,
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
        // a choice taken leads back to the window; so does a new area (it is chosen at once). Labels are several, so their card stays until "Fertig"
        var pick = wrong is null && (act == "set" || (act == "new" && _pick == "area")) ? "" : _pick;
        await Load(c, pick);
        _moreOpen = act is "up" or "down";
        _problem = wrong;
        _added = wrong is null && act == "add";
        return PageResult.Render(wrong is null ? 200 : wrong.Kind == ErrorKind.Conflict ? 409 : 422);
    }

    /// <summary>One choice taken: only a value the card offered counts (the day and the time are checked by the service; "none" is the key that takes them away).</summary>
    private async ValueTask<Error?> SetAsync(PageContext c, FormData form)
    {
        if (_pick.Length == 0) return Error.Invalid("invalid", "There is no such choice here.");
        var id = _v.Item.Id;
        var value = form.Get("value");
        switch (_pick)
        {
            case "day" or "time": return (await c.Run(change, new FactInput(id, _pick, form.Get("none") == "1" ? "" : value))).Error;
            case "repeat":
                // the own rhythm of the same card: "every n units", with weekdays when some are ticked for weeks
                if (form.Get("own") == "1")
                {
                    var unit = form.Get("unit");
                    var days = 0;
                    if (unit == "week")
                        foreach (var posted in form.GetAll("wd"))
                            if (int.TryParse(posted, NumberStyles.None, CultureInfo.InvariantCulture, out var d) && d is >= 1 and <= 7) days |= 1 << (d - 1);
                    if (!int.TryParse(form.Get("n"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 365 || unit is not ("day" or "week" or "month")) return Offered();
                    value = n.ToString(CultureInfo.InvariantCulture) + "-" + unit + (days == 0 ? "" : "-" + days.ToString(CultureInfo.InvariantCulture));
                }
                else if (CheckList.ReadOne(form, "value", Rows()) is not { } chosenRule) return Offered();
                else value = chosenRule;
                return value == "keep" ? null : (await c.Run(change, new FactInput(id, "repeat", value))).Error;
            case "area":
                if (value.Length == 0) return Taken(await c.Run(setArea, new BulkInput([id], null)));
                if (!Guid.TryParse(value, out var area) || !Areas().Any(a => a.Id == area)) return Offered();
                return Taken(await c.Run(setArea, new BulkInput([id], area)));
            case "person":
                if (CheckList.ReadOne(form, "value", Rows()) is not { } who) return Offered();
                return Taken(await c.Run(assign, new BulkInput([id], Guid.TryParse(who, out var person) ? person : null)));
            default:
                return await TickedAsync(c, form, null);
        }

        static Error Offered() => new(ErrorKind.Invalid, "invalid", "That was not offered.", new Dictionary<string, string> { ["value"] = Validator.NotValid });
    }

    // the bulk services leave alone what may not be changed: say so
    private static Error? Taken(Result<BulkResult> r) => r.Error ?? (r.Value.Changed == 0 ? Error.Invalid("invalid", "That cannot be changed here.") : null);

    /// <summary>The labels as ticked in the post (only ones that were offered), and a new one with them.</summary>
    private async ValueTask<Error?> TickedAsync(PageContext c, FormData form, Guid? added)
    {
        var ids = new List<Guid>();
        foreach (var v in form.GetAll("value"))
        {
            if (!Guid.TryParse(v, out var g) || !_labels.Any(x => x.Id == g)) return new Error(ErrorKind.Invalid, "invalid", "That was not offered.", new Dictionary<string, string> { ["value"] = Validator.NotValid });
            ids.Add(g);
        }
        if (added is { } made) ids.Add(made);
        return (await c.Run(setLabels, new ItemLabelsInput(_v.Item.Id, [.. ids.Distinct()]))).Error;
    }

    /// <summary>"Neu …" of the area's and the label's card: it is made (the household's for a household task) and put on the task at once.</summary>
    private async ValueTask<Error?> NewAsync(PageContext c, FormData form)
    {
        if (_pick is not ("area" or "label") || !c.Allows("areas.write")) return Error.Forbidden("forbidden", "You may not change this.");
        var name = form.Get("name");
        var i = _v.Item;
        if (_pick == "area")
        {
            var area = await c.Run(saveArea, new AreaInput(null, name, "folder", i.Household));
            return area.Error ?? Taken(await c.Run(setArea, new BulkInput([i.Id], area.Value)));
        }
        var label = await c.Run(saveLabel, new LabelInput(null, name, _labels.Length % SaveLabel.Colours, i.Household));
        if (label.Error is { } no) return no;
        // without script the ticks do not travel with the new name: the saved ones stay
        if (form.Get("ticks") != "1") return (await c.Run(setLabels, new ItemLabelsInput(i.Id, [.. (_v.Labels ?? []).Select(x => x.LabelId), label.Value]))).Error;
        return await TickedAsync(c, form, label.Value);
    }

    private IEnumerable<AreaRow> Areas() => _areas.Where(a => a.Household || !_v.Item.Household);

    // the rules one press chooses, as ChangeFact takes them, with their words
    private static readonly (string Value, string Key)[] Presets =
        [("once", "win.never"), ("1-day", "rule.every.day.one"), ("1-week", "rule.every.week.one"), ("2-week", "win.two_weeks"), ("1-month", "rule.every.month.one"), ("12-month", "rule.every.year")];

    private string RuleValue() => _v.Item.Rule is not { } r ? "once" : r.Kind == "every" ? r.N.ToString(CultureInfo.InvariantCulture) + "-" + r.Unit : "keep";

    /// <summary>The rows of the choice on the card, the current value on: what <see cref="Define"/> writes and <see cref="SetAsync"/> accepts.</summary>
    private CheckRow[] Rows()
    {
        var i = _v.Item;
        var rows = new List<CheckRow>();
        switch (_pick)
        {
            case "repeat":
                var now = RuleValue();
                // a rule of its own stands on top, chosen
                if (!Presets.Any(p => p.Value == now)) rows.Add(new("keep", null, true, Bits.RuleWords(_texts, i.Rule)));
                foreach (var (value, key) in Presets) rows.Add(new(value, key, value == now));
                break;
            case "person":
                rows.Add(new("", i.Household ? "row.household" : "form.assignee.nobody", i.AssigneeId is null && _v.Rota.Length == 0));
                foreach (var p in _people.Where(p => i.Household || p.Id == _v.Owner || _v.Shared.Any(s => s.Id == p.Id))) rows.Add(new(p.Id.ToString("D"), null, p.Id == i.AssigneeId, p.Name));
                break;
        }
        return [.. rows];
    }

    /// <summary>The card of one choice, at the window's own address; its cross (and Back) leads back to the window.</summary>
    private void Choice(PageBody page)
    {
        var key = _pick switch { "day" => "items.col.due", "time" => "items.col.time", "repeat" => "win.f.repeat", "area" => "items.col.area", "person" => "items.col.whose", _ => "win.f.label" };
        var action = _here + "&pick=" + _pick;
        var body = new List<IComponent>();
        List<IComponent> start = [], end = [];
        if (_problem is { } problem) body.Add(new Problem(problem));
        switch (_pick)
        {
            case "day":
                // one press on a day sends the form
                body.Add(new Form(action, new HiddenField("do", "set"), new CalendarPick("value", _v.Due ?? _v.Item.DueOn, "items.col.due")) { Id = "win-pick", Layout = "" });
                if (_v.Item.Rule is null) start.Add(Without("win.no_day"));
                break;
            case "time":
                body.Add(new Form(action, new HiddenField("do", "set"), new ClockPick("value", _v.Item.Time) { Id = "win-time", Open = true }) { Id = "win-pick", Layout = "" });
                start.Add(Without("win.no_time"));
                end.Add(new Button("clock.done", ButtonKind.Primary) { FormId = "win-pick" });
                break;
            case "repeat":
                body.Add(new Form(action, new HiddenField("do", "set"), new CheckList("value", key, FormState.Empty, Rows()) { AtOnce = true }) { Id = "win-pick", Layout = "" });
                body.Add(OwnRhythm(action));
                end.Add(new Button("common.save", ButtonKind.Primary) { FormId = "win-own", IconName = Ic.Check });
                break;
            case "person":
                body.Add(new Form(action, new HiddenField("do", "set"), new CheckList("value", key, FormState.Empty, Rows()) { AtOnce = true }) { Id = "win-pick", Layout = "" });
                break;
            default:
                body.Add(AreaOrLabel(action, key));
                break;
        }
        page.Title(key).Place(_from.Split('?', '#')[0]).AddDialog(new DialogCard(key, _here, [.. body], [.. start], [.. end], 'm') { AsSheet = true, CrossGoesBack = true });
        page.TitleOf(_v.Item.Title);

        static Button Without(string key) => new(key, ButtonKind.Quiet) { FormId = "win-pick", Name = "none", Value = "1" };
    }

    /// <summary>"Alle [3] [Wochen] am [Mo Di Mi …]", ready to be filled, under the rules one press chooses.</summary>
    private IComponent OwnRhythm(string action)
    {
        var rule = _v.Item.Rule;
        var own = rule is not null && !Presets.Any(p => p.Value == RuleValue());
        var n = own ? rule!.N : 3;
        var unit = own ? (rule!.Kind == "weekdays" ? "week" : rule.Unit) : "week";
        var days = Enumerable.Range(1, 7).Where(d => rule is { Kind: "weekdays" } && (rule.Days & (1 << (d - 1))) != 0).ToArray();
        return new Card(null, new Form(action,
            new HiddenField("do", "set"), new HiddenField("own", "1"),
            new El(Tag.Div,
                new FormControl("n", "win.every", Form, ControlKind.Number, start: n.ToString(CultureInfo.InvariantCulture)).Range("1", "365"),
                new FormSelect("unit", "form.unit", Form, Units, unit)).Class("line"),
            new ShownWhen(Form, "unit", ["week"], new El(Tag.P, new T("win.on_days")), new WeekdayChips("wd", "win.on_days", days)))
        { Id = "win-own", Layout = "stack" });
    }

    private static readonly Choice[] Units = [new("day", "form.unit.day"), new("week", "form.unit.week"), new("month", "form.unit.month")];

    /// <summary>The area (one press chooses) or the labels (ticks, then "Fertig") on the base's picker, with its search from eight on, and a line that makes a new one.</summary>
    private IComponent AreaOrLabel(string action, string key)
    {
        var many = _pick == "label";
        var has = (_v.Labels ?? []).Select(x => x.LabelId.ToString("D")).ToArray();
        PickerItem[] items = many
            ? [.. _labels.Select(l => new PickerItem(l.Id.ToString("D"), l.Name, null, l.Colour))]
            : [.. Areas().Select(a => new PickerItem(a.Id.ToString("D"), a.Name, null, a.Color ?? -1, a.Icon))];
        var parts = new List<IComponent>
        {
            new CategoryPicker(action, "value", items) { Multiple = many, Value = _v.AreaId?.ToString("D"), Selected = has, TitleKey = key, Fields = [("do", "set")] },
        };
        if (_mayAreas)
        {
            var label = many ? "win.new_label" : "win.new_area";
            parts.Add(new El(Tag.Div, new Form(action,
                new HiddenField("do", "new"),
                new FormControl("name", label, FormState.Empty, maxLength: many ? SaveLabel.NameMax : 60).LabelHidden(label).Hints("off").Required(),
                new Button("lines.add", ButtonKind.Tonal) { IconName = Ic.Plus })
            { Layout = "line" }).Set(Attr.Data("new"), ""));
        }
        var card = new El(Tag.Div, [new WinPickScript(), .. parts]).Class("stack");
        return many ? card.Set(Attr.Data("pick-many"), "") : card;
    }

    private sealed class WinPickScript : IComponent
    {
        public void Write(ref Html h) => h.Use("p/WinPick.js");
    }

    public override void Define(PageBody page)
    {
        if (_pick == "all")
        {
            // the form's cross, Cancel and Save lead back to the window
            page.Title("items.edit").Place(_from.Split('?', '#')[0]).AddDialog(ItemForm.Dialog("items.edit", _here + "&pick=all", _here, Form, _areas, _v, _people, _labels, _me, _v.Today, null, crossGoesBack: true));
            page.TitleOf(_v.Item.Title);
            return;
        }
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
        if (_saved) body.Add(new Notice("ok", new T("hint.saved")));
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
            // what one does with a task that lies late: today, or put away (another day: the row "Fällig" below)
            if (open && !step && _v.LateDays > 0)
            {
                if (item.Rule is null) Move("win-today", _v.Today, "win.today", "sun");
                if (item.Household || _v.Mine)
                {
                    body.Add(new Form("/items/" + id + "/archive", new HiddenField("next", back)) { Id = "win-archive", Layout = "" });
                    acts.Add(new Button("win.archive", ButtonKind.Quiet) { FormId = "win-archive", IconName = "archive" });
                }
                void Move(string form, DateOnly day, string key, string icon)
                {
                    body.Add(new Form("/items/bulk/move", new HiddenField("id", id), new HiddenField("day", Days.Text(day)), new HiddenField("next", back)) { Id = form, Layout = "" });
                    acts.Add(new Button(key, ButtonKind.Quiet) { FormId = form, IconName = icon });
                }
            }
            // into the bin without a version (a change in the window raises it), with the list's Undo
            Form? gone = null;
            if (_v.Parent is { } under) gone = new Form("/items/" + under.ToString("D") + "/lines", new HiddenField("do", "delete"), new HiddenField("line", id), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            else if (item.Household || _v.Mine) gone = new Form("/items/bulk", new HiddenField("do", "delete"), new HiddenField("id", id), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            if (gone is not null) { body.Add(gone); last = new Button("common.delete", ButtonKind.QuietDanger) { FormId = DeleteId, IconName = Ic.Trash, IconOnly = true }; }
        }
        var words = _canWrite && open && !step;
        var main = new List<IComponent>();
        if (!words)
        {
            main.Add(new El(Tag.H2, new Text(item.Title)).Class("section-title"));
            if (_v.Note.Length > 0) main.Add(new El(Tag.P, new Text(_v.Note)));
        }
        var adds = _canWrite && !step;
        // the star stands beside the title and switches with one press
        IComponent? starKey = null;
        if (words)
        {
            var on = item.Priority == 1;
            var star = new El(Tag.Div, new PostButton(_here, on ? "list.unstar" : "list.star") { Kind = ButtonKind.Quiet, IconName = "star", IconOnly = true, Fields = [("do", "star"), ("on", on ? "0" : "1")] }).Class("tdb-star");
            if (on) star.Class("on");      // the list's own star: the same thing looks the same
            starKey = star;
        }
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
            TitleEnd = starKey,
            Title = words ? new TaskWords(_here, "value", item.Title, "win.title_field", 200) { Fields = [("do", "title")] } : null,
            Note = words ? new TaskWords(_here, "value", _v.Note, "win.note_field", 2000) { Fields = [("do", "note")] } : null,
        };
        // opened to be read: the field for a step does not take the focus by itself (the fields that save themselves say so on their own)
        body.Add(words ? sheet : new El(Tag.Div, sheet).Set(Attr.Data("rest"), ""));
        body.Add(new TaskMore(_v, _canWrite, _here, _ai, _aiOff, _moreOpen));
        page.Title("win.head").Place(_from.Split('?', '#')[0]).AddDialog(new DialogCard("win.head", _from, [.. body], [], [], 'm') { AsSheet = true });
        page.TitleOf(item.Title);
    }

    /// <summary>The facts, each a key to its change (without write right, on a closed item or on a step nothing to press), and last the way to the item's own page.</summary>
    private TaskFact[] Facts()
    {
        var i = _v.Item;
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
        // the complete form, over the window
        if (May("all")) facts.Add(new(Ic.Sliders, "win.all", new Text(""), _here + "&pick=all"));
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
        var date = Bits.Day(texts.Format, d, _v.Today);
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
