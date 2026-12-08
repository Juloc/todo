using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Today (B2, docs/ARCHITECTURE.md section 7): the week as a strip ("This week · dots = things due", each day a link), then the rows of the day shown: late first and marked, then due,
/// then the done ones greyed with who and when; what is another person's turn is folded under "For others". One service call (one batch of two statements). A tick is a form post that leads back to <c>#item-&lt;id&gt;</c> with
/// the base's hint "Done" and its link "Undo" (<see cref="TakeBackPage"/>); no script on this page.
/// </summary>
[Page("/", "items.read")]
public sealed class TodayPage(ReadToday read, ReadAiToday readAi) : Page
{
    private TodayView _view = new(default, default, [], [], 0, false, [], 0);
    private bool _canWrite;
    private Guid _me;
    private string _next = "/";
    private AiToday _ai = new(false, null);

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _me = c.Caller?.UserId ?? Guid.Empty;
        var result = await c.Run(read, new TodayQuery(Days.Parse(c.Query("day"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        _next = _view.Day == _view.Today ? "/" : "/?day=" + Days.Text(_view.Day);
        // the AI's part (milestone 5): its entry point and this week's card; a failure here never takes Today with it
        if (_view.Day == _view.Today && (await c.Run(readAi, new Base.Service.None())) is { Ok: true } ai) _ai = ai.Value;
    }

    /// <summary>The week as the base's <c>WeekStrip</c> wants it: each day a link to that day (<c>/?day=…</c>), today marked, the shown day chosen, up to three dots for the things due.</summary>
    private static StripDay[] Week(PlanDay[] strip)
    {
        var days = new StripDay[strip.Length];
        for (var k = 0; k < days.Length; k++)
        {
            var d = strip[k];
            days[k] = new StripDay(new DayHead(Recurrence.DayBit(d.Day) + 1, d.Day.Day, d.IsToday), d.Due, d.IsShown, "/?day=" + Days.Text(d.Day));
        }
        return days;
    }

    public override void Define(PageBody page)
    {
        page.Title(_view.Day == _view.Today ? "today.title" : "today.day_title").Layout("narrow stack");
        if (_canWrite && _view.Day == _view.Today) page.Add(new CaptureBar(Form, "/"));
        if (_canWrite && _ai.Available && _view.Day == _view.Today) page.Add(new El(Tag.P, new LinkButton("/ai/new", "tai.entry", ButtonKind.Quiet) { IconName = Ic.Star }));
        if (_canWrite && _ai.Card is { } card) page.Add(new WeekCardPart(card, "/"));
        page.Add(new El(Tag.Div, new T("today.week")).Class("section-label"));
        page.Add(new WeekStrip("today.week_label", Week(_view.Strip)));
        if (_view.Day == _view.Today) page.Add(new El(Tag.Div, new Say("today.due", ("n", _view.Open.ToString(System.Globalization.CultureInfo.InvariantCulture)))).Class("section-label"));
        else page.Add(new El(Tag.Div, new T("today.on_day")).Class("section-label"));
        if (_view.Capped) page.Add(new Notice("warn", new T("today.capped")));
        if (_view.Rows.Length == 0)
            page.Add(new EmptyState(Ic.CheckCircle, _view.Day < _view.Today ? "today.past.title" : "today.empty.title", _view.Day < _view.Today ? "today.past.text" : "today.empty.text",
                _canWrite ? "/items/new" : null, "items.new"));
        else page.Add(new TickRows(_view.Rows, _next, _me));
        // what is another person's turn stays on the page but folded: nothing of the household is hidden (owner, 2026-12-04)
        if (_view.Others.Length > 0)
            page.Add(new FoldCard("today.others", new TickRows(_view.Others, _next, _me)) { SubText = _view.OthersOpen.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        if (_canWrite && _view.Rows.Length > 0) page.Add(new ActionBar(null, null, new LinkButton("/items/new", "items.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }
}
