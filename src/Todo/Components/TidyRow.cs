using System.Globalization;
using Base.Ui;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// What the last run of "Aufräumen" did, above today (the key that opens the window stands in the top bar). After a run of today with something not taken back: what it tidied, how far Google is
/// (counting by itself while it waits), "Rückgängig" for the whole run and, while something is still late, the small key of the window. Both are one key high, so nothing jumps.
/// </summary>
internal sealed class TidyRow(TidyState state, string here) : IComponent
{
    /// <summary>The key of the top bar that opens the window.</summary>
    public static LinkButton Opener(string here) => new("/tidy?from=" + Uri.EscapeDataString(here), "tidy.title", ButtonKind.Tonal) { IconName = "check-all", Dialog = true };

    public void Write(ref Html h)
    {
        if (state.Run is not { } run) return;
        var words = new LiveRegion(Tidy.Region, "/tidy/state", state.Waiting > 0 ? Tidy.Stream : null, new TidyWords(state));
        var undo = new Form("/tidy/undo?run=" + run.ToString("D"), new HiddenField("next", here), new Button("common.undo", ButtonKind.Tonal) { IconName = "undo", Size = ButtonSize.Large }) { SwapParts = Swaps.Board, Layout = "line" };
        new El(Tag.Li, words, undo).Class("cluster").Write(ref h);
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
