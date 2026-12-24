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
            if (open) end.Insert(0, new LinkButton("/items/bulk/move?id=" + id + next, "bulk.move", ButtonKind.Tonal) { IconName = Ic.Calendar, Dialog = true });
            end.Insert(0, new LinkButton("/items/" + id + "/edit", "common.edit", ButtonKind.Tonal) { IconName = Ic.Edit, Dialog = true });
            Form? gone = null;
            if (_v.Parent is { } under) gone = new Form("/items/" + under.ToString("D") + "/lines", new HiddenField("do", "delete"), new HiddenField("line", id), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            else if (item.Household || _v.Mine) gone = new Form("/items/" + id + "/delete", new HiddenField("version", item.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)), new HiddenField("next", _from)) { Id = DeleteId, Layout = "" };
            if (gone is not null) { body.Add(gone); start.Add(new Button("common.delete", ButtonKind.QuietDanger) { FormId = DeleteId, IconName = Ic.Trash }); }
        }
        if (_v.Note.Length > 0) body.Add(new El(Tag.P, new Text(_v.Note)));
        if (item.Holds is { } holds)
        {
            body.Add(new El(Tag.H2, new T(holds == "project" ? "lines.steps" : "lines.checklist")).Class("section-title"));
            body.Add(new LineList(_v, _canWrite, _here));
            if (_canWrite)
                body.Add(new Form(_here,
                    new FormControl("title", holds == "project" ? "lines.new_step" : "lines.new_line", Form, maxLength: 200).LabelHidden(holds == "project" ? "lines.new_step" : "lines.new_line").Hints("off"),
                    new HiddenField("do", "add"), new Button("lines.add", ButtonKind.Tonal) { IconName = Ic.Plus }) { Id = "win-line", Layout = "line" });
        }
        body.Add(new RowList(Facts(next)));
        body.Add(new El(Tag.P, new LinkButton(full, "items.open_page", ButtonKind.Quiet) { IconName = Ic.Eye }));
        page.Title("win.title").Place(_from.Split('?', '#')[0]).AddDialog(new DialogCard("win.title", _from, [.. body], [.. start], [.. end], 'm') { TitleValues = [("title", item.Title)] });
        page.TitleOf(item.Title);
    }

    /// <summary>The facts, one row each: what it is in quiet words, and the value as a link to the change it already has (a dialog; without write right plain words).</summary>
    private ListRow[] Facts(string next)
    {
        var i = _v.Item;
        var id = i.Id.ToString("D");
        var edit = "/items/" + id + "/edit";
        var rows = new List<ListRow>(6);
        void Fact(string icon, string key, string href, IComponent value)
        {
            var shown = _canWrite && i.State == "open" ? new DialogLink(href, value) : value;
            rows.Add(new ListRow(new Lead(icon), new Muted(new T(key)), null, shown));
        }
        Fact(Ic.Calendar, "items.col.due", "/items/bulk/move?id=" + id + next, GBits.Words((ref Html h) => { if (_v.Due is { } d) h.ShortDate(d); else h.Text("–"); if (_v.LateDays > 0) { h.Text(" · "); h.Plural("row.late", _v.LateDays); } }));
        Fact(Ic.Clock, "items.col.time", edit, GBits.Words((ref Html h) => { if (i.Time is { } t) Bits.Time(ref h, t); else h.Text("–"); }));
        Fact(Ic.Refresh, "item.f.repeat", edit, GBits.Words((ref Html h) => Bits.Rule(ref h, i.Rule)));
        Fact(Ic.Folder, "items.col.area", "/items/bulk/area?id=" + id + next, new Text(i.AreaName ?? "–"));
        Fact(Ic.User, "items.col.whose", "/items/bulk/person?id=" + id + next, GBits.Words((ref Html h) => ItemCells.WhoText(ref h, _v)));
        Fact(Ic.Bookmark, "item.f.labels", edit, GBits.Words((ref Html h) => h.Text(_v.Labels is { Length: > 0 } ls ? string.Join(", ", ls.Select(x => x.Name)) : "–")));
        return [.. rows];
    }

    /// <summary>A link that opens its page as a dialog (the script) and is a link without it.</summary>
    private sealed class DialogLink(string href, IComponent words) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use("c/DialogHost.js");
            new El(Tag.A, words).Set(Attr.Href, href).Flag(Attr.DataDialog).Write(ref h);
        }
    }

    /// <summary>The lines of a checklist or the steps of a project, each with its tick (a line's tick is its state, a step's a completion); every act posts to the window itself.</summary>
    private sealed class LineList(ItemView v, bool canWrite, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            var project = v.Item.Holds == "project";
            if (v.Lines.Length == 0) { new Muted(new T(project ? "lines.empty.project" : "lines.empty.checklist")).Write(ref h); return; }
            var rows = new ListRow[v.Lines.Length];
            for (var k = 0; k < rows.Length; k++)
            {
                var line = v.Lines[k];
                var done = line.State == "done";
                var title = new Text(line.Title);
                IComponent name = done ? new Muted(title) { Inline = true } : title;
                if (!canWrite) { rows[k] = new ListRow(new Icon(done ? Ic.CheckCircle : Ic.Clock), name, null); continue; }
                var id = line.Id.ToString("D");
                (string Name, string Value)[] fields = project
                    ? done ? [("do", "unstep"), ("line", id)] : [("do", "step"), ("line", id), ("cid", Guid.CreateVersion7().ToString("D"))]
                    : [("do", done ? "untick" : "tick"), ("line", id)];
                var tick = GBits.Words((ref Html w) => TickButton.Write(ref w, done ? "" : here, done, done ? "row.untick" : "row.tick", done ? here : null, [("title", line.Title)], fields));
                var drop = new PostButton(here, "lines.remove") { IconName = Ic.Trash, IconOnly = true, Fields = [("do", "delete"), ("line", id)] };
                rows[k] = new ListRow(tick, name, null, drop);
            }
            new RowList(rows).Write(ref h);
        }
    }
}
