using Base.Core;
using Base.Service;
using Todo.Data;
using Todo.Logic;

namespace Todo.Services;

/// <summary>
/// What the quick-add sheet posts when it holds several lines: the text, one line per item (empty lines are skipped, at most <see cref="MaxLines"/> lines of 400 characters), and the column whose "+" was pressed, which every line gets
/// with the rules of one line (<see cref="CaptureInput"/>). A day or time chosen beside the field is for one line only.
/// </summary>
public sealed record CaptureLinesInput(string Text, Guid? Area = null, Guid? Person = null, DateOnly? ColumnDay = null, bool Household = false)
{
    public const int MaxLines = 20;
    public const int MaxLine = 400;

    /// <summary>The lines of a text: each with its spaces tidied, empty ones left out.</summary>
    public static string[] Split(string? text) =>
        [.. (text ?? "").Split('\n').Select(l => string.Join(' ', l.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries))).Where(l => l.Length > 0)];

    /// <summary>What one line makes, with the column: the preview and the save both read it here.</summary>
    internal Captured Read(string line, Guid me, DateOnly today, CaptureWords words) =>
        CaptureMake.Read(new CaptureInput(line, Area: Area, Person: Person, ColumnDay: ColumnDay, Household: Household), me, today, words);

    /// <summary>The same check for the preview and the save, so one says what the other will do.</summary>
    public Error? Check()
    {
        var v = new Validator();
        var lines = Split(Text);
        if (lines.Length > MaxLines) v.Fail("text", "too_many_lines");
        else if (lines.Length == 0 || lines.Any(l => l.Length > MaxLine)) v.Fail("text", Validator.OutOfRange);
        return v.Error;
    }
}

/// <summary>One line of the preview: the line, what <see cref="Capture.Parse"/> made of it, the names of the area, person and labels it found, and the field the item would be refused for (null: it can be made).</summary>
public sealed record CapturePreviewRow(string Line, Captured Got, string? Area, string? Person, string[] Labels, string? Problem);

/// <summary>The rows of a preview and the day they were read for.</summary>
public sealed record CapturePreview(DateOnly Today, CapturePreviewRow[] Rows);

/// <summary>Shows what <see cref="CaptureLines"/> would make of each line: the same parse and the same check, nothing is saved.</summary>
[NoTool("the preview of the quick-add sheet")]
public sealed class CapturePreviewLines(Zones zones, TimeProvider time) : Service<CaptureLinesInput, CapturePreview>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override Error? Validate(CaptureLinesInput input) => input.Check();

    protected override async ValueTask<Result<CapturePreview>> Run(Call<CaptureLinesInput> c)
    {
        var words = await CaptureMake.WordsAsync(c.Sql, c.UserId, c.Ct);
        var today = Days.Today(zones, c.Caller, time);
        var rows = CaptureLinesInput.Split(c.In.Text).Select(line =>
        {
            var got = c.In.Read(line, c.UserId, today, words);
            var problem = CaptureMake.ItemOf(got, c.In.Household).Check() is { Fields: { Count: > 0 } f } ? f.Keys.First() : null;
            return new CapturePreviewRow(line, got,
                got.AreaId is { } a ? words.Areas.FirstOrDefault(x => x.Id == a)?.Name : null,
                got.PersonId is { } p ? words.People.FirstOrDefault(x => x.Id == p)?.Name : null,
                got.LabelIds is { } ls ? [.. ls.Select(l => words.Labels.FirstOrDefault(x => x.Id == l)?.Name).OfType<string>()] : [],
                problem);
        }).ToArray();
        return new CapturePreview(today, rows);
    }
}

/// <summary>
/// Makes one item per line, all in ONE transaction through the insert <see cref="CaptureItem"/> uses (<see cref="CaptureMake"/>): when one line cannot be made (the error names it in <c>line_N</c>), nothing is saved. Returns the new ids in the order of the lines.
/// </summary>
[NoTool("the quick-add sheet; a tool makes items with add_item")]
public sealed class CaptureLines(Zones zones, TimeProvider time) : Service<CaptureLinesInput, Guid[]>
{
    public override ServiceInfo Info => new(Op.Write, "items.write");

    protected override Error? Validate(CaptureLinesInput input) => input.Check();

    protected override async ValueTask<Result<Guid[]>> Run(Call<CaptureLinesInput> c)
    {
        var words = await CaptureMake.WordsAsync(c.Tx, c.UserId, c.Ct);
        var today = Days.Today(zones, c.Caller, time);
        var lines = CaptureLinesInput.Split(c.In.Text);
        var ids = new List<Guid>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var made = await CaptureMake.InsertAsync(c, c.In.Read(lines[i], c.UserId, today, words), zones, time, c.In.Household);
            if (!made.Ok)
            {
                var e = made.Error!;
                return e.Kind == ErrorKind.Invalid && e.Fields is { Count: > 0 } f
                    ? new Error(ErrorKind.Invalid, "invalid", "A line cannot be added, so nothing was.", new Dictionary<string, string> { ["line_" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)] = f.Values.First() })
                    : e;
            }
            ids.Add(made.Value);
        }
        return ids.ToArray();
    }
}
