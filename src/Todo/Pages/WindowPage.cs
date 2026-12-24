using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// One task as a window over its list (<c>/items/{id}/window?from=</c>, opened by the row; without script the page itself): the acts Erledigt, Verschieben, Bearbeiten and Löschen, the title, the note, the steps or lines (tick, add, remove), the
/// facts, each a link to the change it already has, and a link to the full page. An act of the foot leads back to the list it came from; what happens to a line or a step stays in the window (its post is answered with the card again).
/// </summary>
[Page("/items/{id:guid}/window", "items.read", MaxBody = 4096)]
public sealed class WindowPage(ReadItem read, AddLine add, TickLine tick, DeleteLine delete, Complete complete, RemoveCompletion remove) : Page
{
    private const string DoneId = "win-done", DeleteId = "win-delete";

    private ItemView _v = default!;
    private bool _canWrite;
    private string _from = "/";
    private string _here = "";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(read, id);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _v = result.Value;
        _from = Back.Path(c.Query("from"), "/");
        _here = "/items/" + id.ToString("D") + "/window?from=" + Uri.EscapeDataString(_from);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("items.write")) return PageResult.From(Error.Forbidden("forbidden", "You may not change this."));
        var parent = c.RouteGuid("id") ?? Guid.Empty;
        await Load(c);      // a post runs without it: the item, its lines and the way back
        if (_v is null) return PageResult.From(Error.NotFound());
        var line = Guid.TryParse(form.Get("line"), out var l) ? l : Guid.Empty;
        // a line or step of THIS item only: the services find it through its parent's visibility
        if (form.Get("do") != "add" && !_v.Lines.Any(x => x.Id == line)) return PageResult.From(Error.NotFound());
        Error? wrong = form.Get("do") switch
        {
            "add" => (await c.Run(add, new LineInput(parent, form.Get("title")))).Error,
            "tick" => (await c.Run(tick, new TickLineInput(line, true))).Error,
            "untick" => (await c.Run(tick, new TickLineInput(line, false))).Error,
            "delete" => (await c.Run(delete, line)).Error,
            "step" => Guid.TryParse(form.Get("cid"), out var cid) && cid != Guid.Empty ? (await c.Run(complete, new CompleteInput(line, cid, null))).Error : Error.Invalid("invalid", "The completion needs its id."),
            "unstep" => _v.Lines.First(x => x.Id == line).CompletionId is { } done ? (await c.Run(remove, done)).Error : null,
            _ => Error.Invalid("invalid", "Unknown step."),
        };
        if (wrong is not null && !(wrong.Fields is { Count: > 0 } && form.Get("do") == "add")) return PageResult.From(wrong);
        await Load(c);
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var item = _v.Item;
        var id = item.Id.ToString("D");
        var full = "/items/" + id + "?from=" + Uri.EscapeDataString(_from);
        var next = BulkIds.NextPart(_from);
        var back = _from + (_from.Contains('#') ? "" : "#item-" + id);
        var open = item.State == "open";
        var body = new List<IComponent>();
        var start = new List<IComponent>();
        var end = new List<IComponent>();
        if (_canWrite)
        {
            // the forms of the foot stand in the body, without a button of their own (the keys name them)
            if (open && item.Holds is null)
            {
                body.Add(new Form("/items/" + id + "/done", new HiddenField("cid", Guid.CreateVersion7().ToString("D")), new HiddenField("next", back)) { Id = DoneId, Layout = "" });
                end.Add(new Button("bulk.done", ButtonKind.Primary) { FormId = DoneId, IconName = Ic.Check });
            }
            else if (open && item.Holds == "project" && Array.Find(_v.Lines, x => x.State != "done") is { } step)
            {
                body.Add(new Form("/items/" + step.Id.ToString("D") + "/done", new HiddenField("cid", Guid.CreateVersion7().ToString("D")), new HiddenField("next", _from)) { Id = DoneId, Layout = "" });
                end.Add(new Button("item.step_done", ButtonKind.Primary) { FormId = DoneId, IconName = Ic.Check });
            }
            // a step of a project has no move, edit, area or person of its own (those services handle items of the top level): the full page stays
            if (_v.Parent is null)
            {
                if (open) end.Insert(0, new LinkButton("/items/bulk/move?id=" + id + next, "bulk.move", ButtonKind.Tonal) { IconName = Ic.Calendar, Dialog = true });
                end.Insert(0, new LinkButton("/items/" + id + "/edit", "common.edit", ButtonKind.Tonal) { IconName = Ic.Edit, Dialog = true });
            }
            Form? gone = null;
            if (_v.Parent is { } under) gone = new Form("/items/" + under.ToString("D") + "/lines", new HiddenField("do", "delete"), new HiddenField("line", id), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            else if (item.Household || _v.Mine) gone = new Form("/items/" + id + "/delete", new HiddenField("version", item.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            if (gone is not null) { body.Add(gone); start.Add(new Button("common.delete", ButtonKind.QuietDanger) { FormId = DeleteId, IconName = Ic.Trash }); }
        }
        var main = new List<IComponent>();
        if (_v.Note.Length > 0) main.Add(new El(Tag.P, new Text(_v.Note)));
        if (item.Holds is { } holds)
        {
            var project = holds == "project";
            main.Add(new El(Tag.H2, new T(project ? "lines.steps" : "lines.checklist")).Class("section-title"));
            main.Add(_v.Lines.Length == 0 ? new Muted(new T(project ? "lines.empty.project" : "lines.empty.checklist")) : TaskSheet.Steps([.. _v.Lines.Select(l => Step(l, project))]));
            if (_canWrite)
                main.Add(new Form(_here,
                    new FormControl("title", project ? "lines.new_step" : "lines.new_line", Form, maxLength: 200).LabelHidden(project ? "lines.new_step" : "lines.new_line").Hints("off"),
                    new HiddenField("do", "add"), new Button("lines.add", ButtonKind.Tonal) { IconName = Ic.Plus }) { Id = "win-line", Layout = "line" });
        }
        body.Add(new TaskSheet(main, Facts(next)));
        body.Add(new El(Tag.P, new LinkButton(full, "items.open_page", ButtonKind.Quiet) { IconName = Ic.Eye }));
        page.Title("win.title").Place(_from.Split('?', '#')[0]).AddDialog(new DialogCard("win.title", _from, [.. body], [.. start], [.. end], 'm') { TitleValues = [("title", item.Title)] });
        page.TitleOf(item.Title);
    }

    /// <summary>The facts, each a key to the change it already has (a dialog; without write right, on a closed item or on a step nothing to press).</summary>
    private TaskFact[] Facts(string next)
    {
        var i = _v.Item;
        var id = i.Id.ToString("D");
        var edit = "/items/" + id + "/edit";
        string? To(string href) => _canWrite && i.State == "open" && _v.Parent is null ? href : null;
        return
        [
            new(Ic.Calendar, "items.col.due", GBits.Words((ref Html h) => { if (_v.Due is { } d) h.ShortDate(d); else h.Text("–"); if (_v.LateDays > 0) { h.Text(" · "); h.Plural("row.late", _v.LateDays); } }), To("/items/bulk/move?id=" + id + next)),
            new(Ic.Clock, "items.col.time", GBits.Words((ref Html h) => { if (i.Time is { } t) Bits.Time(ref h, t); else h.Text("–"); }), To(edit)),
            new(Ic.Refresh, "item.f.repeat", GBits.Words((ref Html h) => Bits.Rule(ref h, i.Rule)), To(edit)),
            new(Ic.Folder, "items.col.area", new Text(i.AreaName ?? "–"), To("/items/bulk/area?id=" + id + next)),
            new(Ic.User, "items.col.whose", GBits.Words((ref Html h) => ItemCells.WhoText(ref h, _v)), To("/items/bulk/person?id=" + id + next)),
            new(Ic.Bookmark, "item.f.labels", GBits.Words((ref Html h) => h.Text(_v.Labels is { Length: > 0 } ls ? string.Join(", ", ls.Select(x => x.Name)) : "–")), To(edit)),
        ];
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
}
