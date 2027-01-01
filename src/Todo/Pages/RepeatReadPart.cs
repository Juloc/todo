using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Todo.Components;
using Todo.Logic;

namespace Todo.Pages;

/// <summary>
/// What a repeat says, for <c>p/Rhythm.js</c>: of a written sentence (<c>?say=</c>) the fields of the line, of the fields (<c>?r=</c>, <see cref="Rhythm.Line.Text"/>) their words, and the months' two choices for the day <c>?day=</c>. Reads nothing of anybody.
/// </summary>
[Part("/repeat/read", "items.read")]
public sealed class RepeatReadPart(Zones zones, TimeProvider time, TextCatalog catalog) : Part
{
    private Rhythm.Line? _line;
    private DateOnly? _start;
    private DateOnly _day;
    private string? _left;
    private TextSet _texts = default!;

    public override ValueTask Load(PageContext c)
    {
        _texts = catalog.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage);
        var today = Days.Today(zones, c.Caller!, time);
        _day = Days.Parse(c.Query("day")) ?? today;
        if (c.Query("say") is { Length: > 0 and <= 80 } said)
        {
            // words that are left over: the line is not filled, and they are named
            if (Rhythm.Read(said, today) is not var (line, start, left)) _left = said.Trim();
            else if (left.Length > 0) _left = left;
            else (_line, _start, _day) = (line, start, start ?? _day);
        }
        else if (c.Query("r") is { Length: > 0 and <= 30 } r && Services.ChangeFact.TryRepeat(r, out var n, out var unit, out var days))
            _line = r == "once" ? Rhythm.Line.Once : Rhythm.Of(new Todo.Data.Rule(unit == "week" && days != 0 ? "weekdays" : r.EndsWith(Rhythm.After, StringComparison.Ordinal) ? "after" : "every", n, unit, days));
        return ValueTask.CompletedTask;
    }

    public override IComponent Define()
    {
        var code = _line is { Month: > 0 } l ? l.Month : Recurrence.NthCode(_day);
        var box = new El(Tag.Span, new Text(_left is not null ? PlainText.Of(_texts, "win.say_left", ("x", _left)) : _line is null ? "" : RhythmWords.Capital(Bits.RuleWords(_texts, _line.Rule()))))
            .Set(Attr.Data("day-label"), RhythmWords.MonthDay(_texts, _day)).Set(Attr.Data("code"), N(code)).Set(Attr.Data("code-label"), RhythmWords.Nth(_texts, code));
        if (_line is not null)
        {
            box.Set(Attr.Data("ok"), "1").Set(Attr.Data("repeats"), _line.Repeats ? "own" : "once").Set(Attr.Data("n"), N(_line.N)).Set(Attr.Data("unit"), _line.Unit)
               .Set(Attr.Data("wd"), string.Join(' ', Enumerable.Range(1, 7).Where(d => (_line.Days & (1 << (d - 1))) != 0).Select(N))).Set(Attr.Data("month"), N(_line.Month)).Set(Attr.Data("from"), _line.FromLast ? "after" : "every");
            if (_start is { } on) box.Set(Attr.Data("start"), Days.Text(on));
        }
        return box;
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}
