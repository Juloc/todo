using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Today (B2, docs/ARCHITECTURE.md section 7): the week as a strip ("This week · dots = things due", each day a link), then the rows of the day shown: late first and marked, then due,
/// then the done ones greyed with who and when. One service call (one batch of two statements). A tick is a form post that leads back to <c>#item-&lt;id&gt;</c> with
/// "Done · Undo" (<see cref="Undo"/>); no script on this page.
/// </summary>
[Page("/", "items.read")]
public sealed class TodayPage(ReadToday read) : Page
{
    private TodayView _view = new(default, default, [], [], 0, false);
    private bool _canWrite;
    private string _next = "/";
    private Undo.Offer? _undo;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, new TodayQuery(Days.Parse(c.Query("day"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        _next = _view.Day == _view.Today ? "/" : "/?day=" + Days.Text(_view.Day);
        _undo = Undo.From(c, _next);
    }

    public override void Define(PageBody page)
    {
        page.Title(_view.Day == _view.Today ? "today.title" : "today.day_title").Layout("narrow stack");
        if (_undo is { } u) page.Add(u.Notice());
        page.Add(new El(Tag.Div, new T("today.week")).Class("section-label"));
        page.Add(new DayStrip(_view.Strip, "today.week_label"));
        if (_view.Day == _view.Today) page.Add(new El(Tag.Div, new Say("today.due", ("n", _view.Open.ToString(System.Globalization.CultureInfo.InvariantCulture)))).Class("section-label"));
        else page.Add(new El(Tag.Div, new T("today.on_day")).Class("section-label"));
        if (_view.Capped) page.Add(new Notice("warn", new T("today.capped")));
        if (_view.Rows.Length == 0)
            page.Add(new EmptyState(Ic.CheckCircle, _view.Day < _view.Today ? "today.past.title" : "today.empty.title", _view.Day < _view.Today ? "today.past.text" : "today.empty.text",
                _canWrite ? "/items/new" : null, "items.new"));
        else page.Add(new TickRows(_view.Rows, _next));
        if (_canWrite && _view.Rows.Length > 0) page.Add(new ActionBar(null, null, new LinkButton("/items/new", "items.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }
}

/// <summary>
/// The undo of a tick and of a removal, without script: the post that ticked (or removed) leads back with <c>undo=</c> (or <c>back=</c>) and the completion's id; the page then shows
/// a notice with one button that posts the opposite (remove, or restore from the trash).
/// </summary>
internal static class Undo
{
    public sealed record Offer(bool Restore, Guid Completion, string Next)
    {
        public IComponent Notice() => new Base.Ui.Notice("ok", new T(Restore ? "hint.removed" : "hint.done"), new UndoButton(this));
    }

    private sealed class UndoButton(Offer o) : IComponent
    {
        public void Write(ref Html h) => PostButton.Write(ref h, "/completions/", o.Completion, o.Restore ? "/restore" : "/remove", "common.undo", ButtonKind.Quiet, Ic.Refresh, false, ("next", o.Next));
    }

    public static Offer? From(PageContext c, string next) =>
        c.QueryGuid("undo") is { } u ? new Offer(false, u, next) : c.QueryGuid("back") is { } b ? new Offer(true, b, next) : null;

    /// <summary>The address to lead back to: <paramref name="next"/> (a local path, else <paramref name="fallback"/>) with one more query value and the row's place.</summary>
    public static string Back(string? next, string fallback, string name, Guid completion, Guid item)
    {
        var to = RequestChecks.LocalOrNull(next) ?? fallback;
        var hash = to.IndexOf('#');
        if (hash >= 0) to = to[..hash];
        return to + (to.Contains('?') ? "&" : "?") + name + "=" + completion.ToString("D") + "#item-" + item.ToString("D");
    }
}
