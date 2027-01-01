using System.Globalization;
using Base.Ui;
using Todo.Data;
using Todo.Google;
using Todo.Logic;

namespace Todo.Components;

/// <summary>The questions about repeats of Google's own, where what needs the person stands on the list, and for a day what was answered, with "Rückgängig".</summary>
internal sealed class SeriesRows(IReadOnlyList<SeriesAsk> asks, string here) : IComponent
{
    public void Write(ref Html h)
    {
        foreach (var a in asks)
        {
            var rule = a.Unit == "week" ? new Rule("weekdays", a.N, "week", 1 << Recurrence.DayBit(a.Next)) : new Rule("every", a.N, a.Unit, 0);
            var text = PlainText.Of(h.Texts, a.Answer is null ? "series.ask" : a.Answer == "yes" ? "series.yes_done" : "series.no_done", ("title", a.Title), ("rhythm", a is { Unit: "week", N: 1 }
                ? PlainText.Of(h.Texts, "series.each_day", ("day", PlainText.Of(h.Texts, "fmt.weekday_long." + (Recurrence.DayBit(a.Next) + 1).ToString(CultureInfo.InvariantCulture))))
                : Bits.RuleWords(h.Texts, rule)));
            List<IComponent> keys = [new HiddenField("next", here), new HiddenField("list", a.List.ToString("D")), new HiddenField("key", a.Key)];
            if (a.Answer is null)
            {
                keys.Add(new Button("series.yes", ButtonKind.Primary) { Name = "answer", Value = "yes" });
                keys.Add(new Button("series.no", ButtonKind.Tonal) { Name = "answer", Value = "no" });
            }
            else keys.Add(new Button("common.undo", ButtonKind.Tonal) { Name = "answer", Value = "undo", IconName = "undo" });
            new Notice(a.Answer is null ? "accent" : "", new Text(text), new Form("/series", [.. keys]) { Layout = "line" }).Write(ref h);
        }
    }
}
