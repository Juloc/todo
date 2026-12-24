using System.Globalization;
using Base.Ui;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The row of "Aufräumen" at the top of the column of what is late. Before a run: one wide key that opens the window (from <see cref="From"/> overdue tasks on). After a run of today with something not taken back: what it tidied, how far Google is
/// (counting by itself while it waits), "Rückgängig" for the whole run and, while something is still late, the small key of the window. Both are one key high, so nothing jumps.
/// </summary>
internal sealed class TidyRow(TidyState state, int late, string here) : IComponent
{
    public const int From = 5;

    private const string Symbol = "check-all";

    public void Write(ref Html h)
    {
        var window = "/tidy?from=" + Uri.EscapeDataString(here);
        if (state.Run is not { } run)
        {
            new El(Tag.Li, new LinkButton(window, "tidy.title", ButtonKind.Tonal) { IconName = Symbol, Wide = true, Dialog = true }).Class("cluster").Write(ref h);
            return;
        }
        var words = new LiveRegion(Tidy.Region, "/tidy/state", state.Waiting > 0 ? Tidy.Stream : null, new TidyWords(state));
        var undo = new Form("/tidy/undo?run=" + run.ToString("D"), new HiddenField("next", here), new Button("common.undo", ButtonKind.Tonal) { IconName = "undo", Size = ButtonSize.Large }) { SwapParts = Swaps.Board, Layout = "line" };
        var row = new El(Tag.Li, words, undo).Class("cluster");
        if (late > 0) row.Add(new LinkButton(window, "tidy.title", ButtonKind.Tonal) { IconName = Symbol, IconOnly = true, Dialog = true, Size = ButtonSize.Large });
        row.Write(ref h);
    }
}

/// <summary>What the last run tidied and, under it in small print, how far Google is with it. The same markup at load and from <c>/tidy/state</c>.</summary>
internal sealed class TidyWords(TidyState state) : IComponent
{
    public void Write(ref Html h)
    {
        var box = new El(Tag.Div).Class("grow");
        if (state.Run is not null)
        {
            box.Add(new El(Tag.Div, new Say("tidy.row.done", ("n", N(state.Changed)))));
            List<IComponent> google = [];
            if (state.Waiting > 0) google.Add(new Say("tidy.row.google", ("n", N(state.Google - state.Waiting - state.Refused)), ("of", N(state.Google))));
            if (state.Refused > 0) google.Add(new Say("tidy.row.refused", ("n", N(state.Refused))));
            if (google.Count == 2) google.Insert(1, new Text(" · "));
            if (google.Count > 0) box.Add(new El(Tag.Small, [.. google]));
        }
        box.Write(ref h);
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}
