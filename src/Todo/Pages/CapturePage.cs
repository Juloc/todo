using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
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
    private CapturePreview? _rows;
    private bool _failed;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _next = Back.Path(form.Get("next"));
        var lines = CaptureLinesInput.Split(form.Get("text"));
        var drop = int.TryParse(form.Get("drop"), NumberStyles.None, CultureInfo.InvariantCulture, out var k) && k >= 1 && k <= lines.Length ? k : 0;
        if (drop > 0) lines = [.. lines.Where((_, i) => i != drop - 1)];
        var adding = form.Get("do") == "add" && drop == 0;
        if (lines.Length == 0) return PageResult.Redirect(_next, "hint.capture_empty");
        if (lines.Length == 1 && drop == 0 && !adding)
        {
            var one = await c.Run(capture, new CaptureInput(lines[0]));
            if (one.Ok)
            {
                var to = _next;
                return PageResult.Redirect(to + (to.Contains('?') ? "&" : "?") + "added=" + one.Value.ToString("D"));
            }
            return one.Error!.Fields is { Count: > 0 } ? PageResult.Redirect(_next, "hint.capture_empty") : PageResult.From(one.Error!);
        }
        _text = string.Join('\n', lines);
        var input = new CaptureLinesInput(_text);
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
        };
        if (_rows is not null) fields.Add(new PreviewList(_rows, _failed));
        page.Title("capture.lines_title").AddDialog(new DialogCard("capture.lines_title", _next,
            [new Form("/capture", [.. fields]) { Id = id, Layout = "stack" }],
            [],
            [new LinkButton(_next, "common.cancel", ButtonKind.Neutral) { IconName = Ic.X },
             new Button("capture.add_n", ButtonKind.Primary) { FormId = id, IconName = Ic.Plus, Name = "do", Value = "add", Words = [("n", count)] }], 'm'));
    }

    /// <summary>"Das wird angelegt": a row per line with its title and the parts that were understood as small badges, and the cross that drops the line.</summary>
    private sealed class PreviewList(CapturePreview preview, bool failed) : IComponent
    {
        public void Write(ref Html h)
        {
            if (failed) new Notice("danger", new T("capture.add_failed")).Write(ref h);
            h.Open(Tag.P); h.Class("muted"u8); h.T("capture.preview"); h.Close(Tag.P);
            h.Open(Tag.Ul); h.Class("list"u8);
            for (var i = 0; i < preview.Rows.Length; i++)
            {
                var row = preview.Rows[i];
                h.Open(Tag.Li); h.Open(Tag.Div); h.Class("row"u8); h.Class("wrap"u8);
                h.Open(Tag.Span); h.Class("g"u8);
                h.Open(Tag.Span); h.Class("rn"u8); h.Text(row.Got.Title.Length > 0 ? row.Got.Title : row.Line); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("row-chips"u8);
                if (row.Problem is not null) Badge.Write(ref h, row.Problem == "title" ? "capture.bad_title" : "capture.bad_line", BadgeKind.Danger);
                if (row.Got.Day is { } day) { Open(ref h, Ic.Calendar); h.ShortDate(day); h.Close(Tag.Span); }
                if (row.Got.Time is { } time) { Open(ref h, Ic.Clock); Bits.Time(ref h, time); h.Close(Tag.Span); }
                if (row.Got.Minutes is { } min) { Open(ref h, Ic.Clock); h.T("capture.minutes", [("n", min)]); h.Close(Tag.Span); }
                if (row.Got.Repeat is { } rep) { Open(ref h, Ic.Refresh); Bits.Rule(ref h, new Rule(rep.Comes, rep.N, rep.Unit, rep.Days)); h.Close(Tag.Span); }
                if (row.Got.Priority is 1 or 3) { Open(ref h, Ic.Star); h.T(row.Got.Priority == 1 ? "form.priority.first" : "form.priority.last"); h.Close(Tag.Span); }
                if (row.Area is { } area) { Open(ref h, Ic.Folder); h.Text(area); h.Close(Tag.Span); }
                if (row.Person is { } who) { Open(ref h, Ic.User); h.Text(who); h.Close(Tag.Span); }
                foreach (var label in row.Labels) { Open(ref h, Ic.Bookmark); h.Text(label); h.Close(Tag.Span); }
                h.Close(Tag.Span);
                h.Close(Tag.Span);
                new Button("capture.remove", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true, Name = "drop", Value = (i + 1).ToString(CultureInfo.InvariantCulture), NoValidate = true }.Write(ref h);
                h.Close(Tag.Div); h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }

        private static void Open(ref Html h, string icon)
        {
            h.Gap();
            h.Open(Tag.Span); h.Class("badge"u8);
            Icon.Write(ref h, icon);
        }
    }
}
