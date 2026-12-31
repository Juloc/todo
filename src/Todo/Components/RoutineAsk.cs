using Base.Ui;
using Todo.Logic;

namespace Todo.Components;

/// <summary>
/// The one question of a found rhythm, one line over the board: "Routine? Müll rausbringen, wöchentlich" with yes and no at its end; the next one stands there once this one is answered. It waits while the
/// banner of the guided setup stands. The part is always written, so an answer and the Undo of the notice change it in place. "None of them" is among the page's acts.
/// </summary>
internal sealed class RoutineAsk(RoutineFound[] found, string next) : IComponent
{
    private const string FormId = "routine-ask";

    public static Button NoneOfThem => new("routine.none", ButtonKind.Tonal) { FormId = FormId, Name = "answer", Value = "none", IconName = Ic.X };

    public void Write(ref Html h) => new SwapPart("routine", found.Length == 0 ? [] : [new AfterSetup(Line(found[0]))]) { AfterDialog = true }.Write(ref h);

    private NoteLine Line(RoutineFound one)
    {
        var rhythm = one.Unit == "month" ? "routine.month" : one.N == 2 ? "routine.fortnight" : "routine.week";
        var form = new Form("/routines", new HiddenField("key", one.Key), new HiddenField("next", next),
            new Button("routine.yes", ButtonKind.Primary) { Name = "answer", Value = "yes" },
            new Button("routine.no", ButtonKind.Tonal) { Name = "answer", Value = "no" }) { Id = FormId, Layout = "line", SwapParts = Swaps.Board };
        return new NoteLine(new El(Tag.Strong, new T("routine.ask")), new Text(one.Title), new EndBox(form)) { Tail = new T(rhythm) };
    }
}
