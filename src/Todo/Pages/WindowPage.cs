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
/// save themselves (<see cref="ChangeFact"/>), the steps with a field for one more, the facts, each a key to its change, and "Alle Angaben" for the full form. An act leads back to the list it came from; everything else is answered with the card again.
/// </summary>
[Page("/items/{id:guid}/window", "items.read", MaxBody = 32768)]
public sealed class WindowPage(ReadItem read, ListPeople people, AddLine add, TickLine tick, DeleteLine delete, Complete complete, RemoveCompletion remove, ChangeFact change) : Page
{
    private const string DoneId = "win-done", DeleteId = "win-delete";

    private ItemView _v = default!;
    private PersonRow[] _people = [];
    private bool _canWrite;
    private bool _added;          // a step was just added: the cursor stands in the field again
    private Error? _problem;      // a change that was refused: the card says why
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
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("items.write")) return PageResult.From(Error.Forbidden("forbidden", "You may not change this."));
        var parent = c.RouteGuid("id") ?? Guid.Empty;
        await Load(c);      // a post runs without it: the item, its lines and the way back
        if (_v is null) return PageResult.From(Error.NotFound());
        var act = form.Get("do");
        var line = Guid.TryParse(form.Get("line"), out var l) ? l : Guid.Empty;
        // a line or step of THIS item only: the services find it through its parent's visibility
        if (act is not ("add" or "title" or "note") && !_v.Lines.Any(x => x.Id == line)) return PageResult.From(Error.NotFound());
        Error? wrong = act switch
        {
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
        _problem = wrong;
        _added = wrong is null && act == "add";
        return PageResult.Render(wrong is null ? 200 : wrong.Kind == ErrorKind.Conflict ? 409 : 422);
    }

    public override void Define(PageBody page)
    {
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
            if (open && !step) acts.Add(new LinkButton("/items/bulk/move?id=" + id + BulkIds.NextPart(_from), "bulk.move", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true });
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

    /// <summary>The facts, each a key to its change (without write right, on a closed item or on a step nothing to press), and last the way into the full form.</summary>
    private TaskFact[] Facts()
    {
        var i = _v.Item;
        var id = i.Id.ToString("D");
        var edit = "/items/" + id + "/edit?from=" + Uri.EscapeDataString(_here);
        var next = BulkIds.NextPart(_from);
        string? To(string href) => _canWrite && i.State == "open" && _v.Parent is null ? href : null;
        var due = _v.Due ?? i.DueOn;
        List<TaskFact> facts =
        [
            new(Ic.Calendar, "items.col.due", GBits.Words((ref Html h) => h.Text(DayWords(h.Texts, due))), To("/items/bulk/move?id=" + id + next)) { Danger = i.State == "open" && due < _v.Today },
            new(Ic.Clock, "items.col.time", GBits.Words((ref Html h) => { if (i.Time is { } t) Bits.Time(ref h, t); else h.Text("–"); }), To(edit)),
            new(Ic.Refresh, "win.f.repeat", GBits.Words((ref Html h) => Bits.Rule(ref h, i.Rule)), To(edit)),
            new(Ic.Folder, "items.col.area", new Text(i.AreaName ?? "–"), To("/items/bulk/area?id=" + id + next)),
            new(Ic.User, "items.col.whose", GBits.Words(Whom), To("/items/bulk/person?id=" + id + next)),
            new(Ic.Bookmark, "win.f.label", GBits.Words((ref Html h) => h.Text(_v.Labels is { Length: > 0 } ls ? string.Join(", ", ls.Select(x => x.Name)) : "–")), To(edit)),
        ];
        if (_canWrite && _v.Parent is null) facts.Add(new(Ic.Sliders, "win.all", new Text(""), edit));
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
