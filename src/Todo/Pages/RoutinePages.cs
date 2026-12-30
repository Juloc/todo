using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Services;

namespace Todo.Pages;

/// <summary>"Wird daraus eine Routine?": the answer, and after a "yes" the notice with its Undo.</summary>
[Page("/routines", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class RoutinePage(AnswerRoutine answer) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var back = Back.Path(Back.Next(c, form), "/");
        var result = await c.Run(answer, new RoutineAnswer(form.Get("key"), form.Get("answer")));
        if (!result.Ok) return PageResult.From(result.Error!);
        if (result.Value is not { } made) return PageResult.Redirect(back);
        var undo = new HintAction("/routines/undo?item=" + made.Item.ToString("D") + "&v=" + made.Version.ToString(CultureInfo.InvariantCulture)
            + (made.Day is { } day ? "&day=" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "")
            + "&at=" + made.At.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "&next=" + Uri.EscapeDataString(back), "common.undo", Post: true);
        return PageResult.Redirect(back, "hint.routine", null, undo);
    }
}

[Page("/routines/undo", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class RoutineUndoPage(UndoRoutine undo) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(c.Query("item"), out var item) || !int.TryParse(c.Query("v"), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            || !long.TryParse(c.Query("at"), NumberStyles.None, CultureInfo.InvariantCulture, out var ms) || ms > 253402300799999)
            return PageResult.Fail(Error.Invalid("invalid", "The routine is not named."));
        DateOnly? day = DateOnly.TryParseExact(c.Query("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        var result = await c.Run(undo, new RoutineMade(item, version, day, DateTimeOffset.FromUnixTimeMilliseconds(ms)));
        return result.Ok ? PageResult.Redirect(Back.Path(Back.Next(c, form), "/"), "hint.restored") : PageResult.From(result.Error!);
    }
}
