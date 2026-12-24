using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Services;

namespace Todo.Pages;

/// <summary>"Rückgängig" in the list's row: the whole run goes back; with script the board is swapped in place, as after a tick.</summary>
[Page("/tidy/undo", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class TidyUndoPage(UndoTidy undo) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(c.Query("run"), out var run)) return PageResult.From(Error.NotFound());
        var result = await c.Run(undo, new TidyUndoInput(run));
        if (!result.Ok) return PageResult.From(result.Error!);
        var to = Back.Path(Back.Next(c, form), "/");
        var u = result.Value;
        return u.Left > 0 ? PageResult.Redirect(to, "hint.tidy_undone_left", [("n", u.Undone), ("left", u.Left)]) : PageResult.Redirect(to, "hint.tidy_undone", [("n", u.Undone)]);
    }
}

/// <summary>The words of the list's row again, when the sync says Google got further.</summary>
[Part("/tidy/state", "items.read")]
public sealed class TidyStatePart(ReadTidyState read) : Part
{
    private TidyState _state = new(null, 0, 0, 0, 0);

    public override async ValueTask Load(PageContext c) => _state = (await c.Run(read, new None())) is { Ok: true } state ? state.Value : _state;

    public override IComponent Define() => new TidyWords(_state);
}
