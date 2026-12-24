using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Logic;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// What the quick-add sheet posts (<c>/capture</c>). One line makes the item at once and leads back to <c>next</c> with a hint (an empty line asks for words). Several lines (one per item, empty lines skipped, at most 20) answer with the preview
/// as a page step, which works without script: a field with the lines, then "Das wird angelegt" with one row per line (title and the parts that were understood) and a cross per row (a post that drops the line and shows the preview again);
/// "N hinzufügen" saves all lines in one transaction (<see cref="CaptureLines"/>: one that cannot be made saves none, and the preview marks its row). Cancel leads back to <c>next</c>.
/// </summary>
[Page("/capture", "items.write", PostOnly = true, MaxBody = 16384)]
public sealed class CapturePage(CaptureItem capture, CaptureLines add, CapturePreviewLines preview) : Page
{
    private string _text = "";
    private string _next = "/";
    private Guid? _area, _person;
    private DateOnly? _columnDay;
    private bool _household;
    private CapturePreview? _rows;
    private bool _failed;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _next = Back.Path(form.Get("next"));
        // the column whose "+" was pressed: every line gets it, and the preview keeps it
        _area = Guid.TryParse(form.Get("area"), out var area) ? area : null;
        _person = Guid.TryParse(form.Get("person"), out var person) ? person : null;
        _columnDay = Days.Parse(form.Get("colday"));
        _household = form.Get("household") == "1";
        var lines = CaptureLinesInput.Split(form.Get("text"));
        var drop = int.TryParse(form.Get("drop"), NumberStyles.None, CultureInfo.InvariantCulture, out var k) && k >= 1 && k <= lines.Length ? k : 0;
        if (drop > 0) lines = [.. lines.Where((_, i) => i != drop - 1)];
        var adding = form.Get("do") == "add" && drop == 0;
        if (lines.Length == 0) return PageResult.Redirect(_next, "hint.capture_empty");
        if (lines.Length == 1 && drop == 0 && !adding)
        {
            // one line only takes what was chosen beside the field; several lines are read each for itself
            if (!WhenPick.TryRead(form, out var day, out var at, out _)) return PageResult.Fail(Error.Invalid("invalid", "That is no day or time."));
            var one = await c.Run(capture, new CaptureInput(lines[0], day, at, _area, _person, _columnDay, _household, form.Get("noday") == "1", form.Get("notime") == "1"));
            if (one.Ok)
            {
                var to = _next;
                return PageResult.Redirect(to + (to.Contains('?') ? "&" : "?") + "added=" + one.Value.ToString("D"));
            }
            return one.Error!.Fields is { Count: > 0 } ? PageResult.Redirect(_next, "hint.capture_empty") : PageResult.From(one.Error!);
        }
        _text = string.Join('\n', lines);
        var input = new CaptureLinesInput(_text, _area, _person, _columnDay, _household);
        if (input.Check() is { } wrong) return PageResult.Again(wrong);
        if (adding)
        {
            var made = await c.Run(add, input);
            if (made.Ok) return PageResult.Redirect(_next, "hint.captured_n", [("n", made.Value.Length)]);
            if (made.Error!.Kind != ErrorKind.Invalid) return PageResult.From(made.Error!);
            _failed = true;
        }
        var shown = await c.Run(preview, input);
        if (!shown.Ok) return PageResult.From(shown.Error!);
        _rows = shown.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        const string id = "capture-lines";
        var rows = _rows?.Rows ?? [];
        var count = rows.Length.ToString(CultureInfo.InvariantCulture);
        var fields = new List<IComponent>
        {
            new FormControl("text", "capture.lines_field", Form, ControlKind.Multiline, 4000, _text),
            new HiddenField("next", _next),
            new HiddenField("area", _area?.ToString("D") ?? ""), new HiddenField("person", _person?.ToString("D") ?? ""),
            new HiddenField("colday", _columnDay is { } d ? Days.Text(d) : ""), new HiddenField("household", _household ? "1" : ""),
        };
        if (_rows is not null) fields.Add(new PreviewList(_rows, _failed));
        page.Title("capture.lines_title").AddDialog(new DialogCard("capture.lines_title", _next,
            [new Form("/capture", [.. fields]) { Id = id, Layout = "stack" }],
            [],
            [new LinkButton(_next, "common.cancel", ButtonKind.Neutral) { IconName = Ic.X },
             rows.Length > 0
                 ? new Button("capture.add_n", ButtonKind.Primary) { FormId = id, IconName = Ic.Plus, Name = "do", Value = "add", Words = [("n", count)] }
                 : new Button("common.next", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 'm'));
    }

    /// <summary>"Das wird angelegt": base rows (<see cref="RowList"/>, <see cref="ListRow"/>), one per line, with its title, what was understood as a quiet second line, a danger badge for a line that cannot be made, and the cross that drops the line.</summary>
    private sealed class PreviewList(CapturePreview preview, bool failed) : IComponent
    {
        public void Write(ref Html h)
        {
            if (failed) new Notice("danger", new T("capture.add_failed")).Write(ref h);
            new Muted(new T("capture.preview")).Write(ref h);
            var rows = new IComponent[preview.Rows.Length];
            for (var i = 0; i < preview.Rows.Length; i++)
            {
                var row = preview.Rows[i];
                var drop = new Button("capture.remove", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true, Name = "drop", Value = (i + 1).ToString(CultureInfo.InvariantCulture), NoValidate = true };
                IComponent[] end = row.Problem is null ? [drop] : [new Badge(row.Problem == "title" ? "capture.bad_title" : "capture.bad_line", BadgeKind.Danger), drop];
                rows[i] = new ListRow(new Lead(Ic.CheckCircle, row.Problem is null ? null : "d"), new Text(row.Got.Title.Length > 0 ? row.Got.Title : row.Line), new Understood(row), end);
            }
            new RowList(rows).Write(ref h);
        }
    }

    /// <summary>The parts of one line that were understood, as words joined by a dot ("morgen · 18:00 · Haushalt · Sam"); nothing when none was.</summary>
    private sealed class Understood(CapturePreviewRow row) : IComponent
    {
        public void Write(ref Html h)
        {
            var first = true;
            void Dot(ref Html h) { if (!first) h.Text(" · "); first = false; }
            if (row.Got.Day is { } day) { Dot(ref h); h.ShortDate(day); }
            if (row.Got.Time is { } time) { Dot(ref h); Bits.Time(ref h, time); }
            if (row.Got.Minutes is { } min) { Dot(ref h); h.T("capture.minutes", [("n", min)]); }
            if (row.Got.Repeat is { } rep) { var start = first; Dot(ref h); Bits.Rule(ref h, new Rule(rep.Comes, rep.N, rep.Unit, rep.Days), capital: start); }
            if (row.Got.Priority is 1 or 3) { Dot(ref h); h.T(row.Got.Priority == 1 ? "form.priority.first" : "form.priority.last"); }
            if (row.Area is { } area) { Dot(ref h); h.Text(area); }
            if (row.Person is { } who) { Dot(ref h); h.Text(who); }
            foreach (var label in row.Labels) { Dot(ref h); h.Text("@" + label); }
        }
    }
}
