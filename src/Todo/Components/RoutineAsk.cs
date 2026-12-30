using Base.Ui;
using Todo.Logic;

namespace Todo.Components;

/// <summary>The one question of a found rhythm, over the list: "Wird daraus eine Routine? Müll rausbringen, jede Woche" with yes, no and "none of them". The next one stands there once this one is answered.</summary>
internal sealed class RoutineAsk(RoutineFound found, int more, string next) : IComponent
{
    public void Write(ref Html h)
    {
        var rhythm = found.Unit == "month" ? "routine.month" : found.N == 2 ? "routine.fortnight" : "routine.week";
        var words = new El(Tag.Div, new El(Tag.Strong, new T("routine.ask")), new El(Tag.Div, new Say(rhythm, ("title", found.Title))));
        var buttons = new List<IComponent>
        {
            new HiddenField("key", found.Key), new HiddenField("next", next),
            new Button("routine.yes", ButtonKind.Primary) { IconName = Ic.Check, Name = "answer", Value = "yes" },
            new Button("routine.no", ButtonKind.Tonal) { IconName = Ic.X, Name = "answer", Value = "no" },
        };
        if (more > 0) buttons.Add(new Button("routine.none", ButtonKind.Quiet) { Name = "answer", Value = "none" });
        Notice.Info(words, new Form("/routines", [.. buttons]) { Layout = "line" }).Write(ref h);
    }
}
