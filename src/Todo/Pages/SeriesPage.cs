using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Google;

namespace Todo.Pages;

/// <summary>The answer to "Als Wiederholung führen?" and its undo; back to the list it was asked on.</summary>
[Page("/series", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class SeriesPage(AnswerSeries answer) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("list"), out var list) || form.Get("answer") is not ("yes" or "no" or "undo") || form.Get("key") is not { Length: > 0 and <= 1100 } key) return PageResult.From(Error.NotFound());
        var result = await c.Run(answer, new SeriesAnswer(list, key, form.Get("answer"),
            [.. form.Get("items").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(500).Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty)]));
        var to = Back.Path(Back.Next(c, form), "/");
        if (!result.Ok) return PageResult.From(result.Error!);
        return result.Value == "changed" ? PageResult.Redirect(to, "hint.series_changed") : PageResult.Redirect(to);
    }
}
