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
/// the base's hint "Done" and its link "Undo" (a button that posts the removal); with script (<see cref="TickInPlace"/>) the tick and its undo update the page where it is.
/// </summary>
// PERF-04: up to 50 rows in each of three groups (late and due, done, for others) at about 1 kB a row: the tick's form, the columns of a computer and the second line of a phone (the same facts twice, A11 and C7), so the page may write 160 kB
// the rows' labels and the sheet's words are one more trip (ReadRowExtras), so the page may make four trips
[Budget(Kb = 160, Trips = 4)]
[Page("/", "items.read")]
public sealed class TodayPage(ReadToday read, ReadAiToday readAi, ReadItem readOne, ReadItemRow readRow, TodoBadges badges, ReadRowExtras readExtras) : Page
{
    private TodayView _view = new(default, default, [], [], 0, false, [], 0);
    private bool _canWrite;
    private CaptureWords _words = CaptureWords.None;
    private string _next = "/";
    private AiToday _ai = new(false, null);
    private ItemView? _open;
    private ItemRow? _added;               // ?added=<id>: the item the capture line just made, for the line under the field
    private DateOnly _addedToday;
    private bool _addedAsked;
    private RowLabels _labels = RowLabels.None;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, new TodayQuery(Days.Parse(c.Query("day"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var extras = await RowLabels.Read(c, readExtras, _view.Rows.Concat(_view.Others).Where(r => r.Done is null).Select(r => r.Item.Id), words: _canWrite);      // the rows' labels and the sheet's words in one call
        _labels = RowLabels.Of(extras.Labels);
        _words = extras.Words;
        if (_view.Day == _view.Today) badges.Set(c.Caller?.UserId ?? Guid.Empty, _view.Inbox, _view.Open);
        _next = _view.Day == _view.Today ? "/" : "/?day=" + Days.Text(_view.Day);
        // the AI's part (milestone 5): its entry point and this week's card; a failure here never takes Today with it
        if (_view.Day == _view.Today && (await c.Run(readAi, new Base.Service.None())) is { Ok: true } ai) _ai = ai.Value;
        // the panel the address asks for (a click on a row, written by the page itself without script, PAGE-01): the same service and permission as the panel's own part
        if (c.QueryGuid(TablePanel<TodayRow>.Query) is { } openId && await c.Run(readOne, openId) is { Ok: true } one) _open = one.Value;
        if (_canWrite && c.QueryGuid("added") is { } addedId)
        {
            _addedAsked = true;
            if (await c.Run(readRow, addedId) is { Ok: true } row && row.Value.Items.Items.Count > 0) { _added = row.Value.Items.Items[0]; _addedToday = row.Value.Today; }
        }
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

    private static string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// UI rule A11: on a computer the page uses the whole content area. Left the main column (the capture line and the items as one table with its groups), right the side column (the week, the weekly card, the numbers);
    /// on a phone the two stand under each other and the table's rows have two lines (C7).
    /// </summary>
    public override void Define(PageBody page)
    {
        var isToday = _view.Day == _view.Today;
        page.Title(isToday ? "today.title" : "today.day_title").Layout("stack");
        if (_canWrite && _ai.Available && isToday) page.Action(new LinkButton("/ai/new", "tai.entry", ButtonKind.Quiet) { IconName = Ic.Star });
        var late = _view.Rows.Where(r => r.Done is null && r.LateDays > 0).ToArray();
        var due = _view.Rows.Where(r => r.Done is null && r.LateDays == 0).ToArray();
        var done = _view.Rows.Where(r => r.Done is not null).ToArray();
        var lateCount = late.Length;

        var main = new List<IComponent>();
        main.Add(new El(Tag.P, new DayLine(_view.Day, _view.Open, lateCount)).Class("muted").Class("day-line"));
        if (_canWrite && isToday) { main.Add(new CaptureBar(Form, "/")); main.Add(new AddBar("/", _words)); }
        if (_added is { } added) main.Add(new CapturedLine(added, _addedToday));
        else if (_addedAsked) main.Add(new Toast(new T("hint.captured")));
        if (_canWrite) main.Add(new TickInPlace());
        if (_view.Capped) main.Add(new Notice("warn", new T("today.capped")));
        var groups = new List<IComponent>();
        var openId = _open?.Item.Id;
        void Add(string key, TodayRow[] rows) { if (rows.Length > 0) groups.Add(TodayTable.Group(key, rows, _view.Today, _view.Day, _next, openId, groups.Count == 0, _labels)); }
        Add("today.g.late", late);
        Add(isToday ? "today.g.today" : "today.g.day", due);
        Add("today.g.done", done);
        // what is another person's turn stays on the page as a group of the table: nothing of the household is hidden (owner, 2026-12-04)
        Add("today.others", _view.Others);
        if (groups.Count == 0)
            groups.Add(new EmptyState(Ic.CheckCircle, _view.Day < _view.Today ? "today.past.title" : "today.empty.title", _view.Day < _view.Today ? "today.past.text" : "today.empty.text",
                _canWrite ? "/items/new" : null, "items.new"));
        main.Add(new El(Tag.Div, [.. groups]).Class("today-groups"));
        // slice C: the next seven days folded to one line under the day's groups, a link to Demnächst; the menu's counts come from TodoBadges (set in Load)
        if (isToday) main.Add(new El(Tag.A, new Icon(Ic.Clock), new Say("up.folded", ("n", N(_view.Ahead)))).Class("up-folded").Set(Attr.Href, "/upcoming"));

        var side = new List<IComponent>
        {
            new Card("today.week", new WeekStrip("today.week_label", Week(_view.Strip)), new El(Tag.P, new T("today.week_hint")).Class("muted small")),      // F02: a plain title, the dots explained under it
        };
        if (_canWrite && _ai.Card is { } card) side.Add(new WeekCardPart(card, "/"));
        side.Add(new Card("today.numbers", new NumberTrio(
            new TrioItem(new Text(N(_view.Open)), new T("today.n.open")),
            new TrioItem(new Text(N(lateCount)), new T("today.n.late")),
            new TrioItem(new Text(N(_view.WeekDone)), new T("today.n.week")))));

        page.Add(new El(Tag.Div, new El(Tag.Div, new El(Tag.Div, [.. main]).Class("today-main"), new El(Tag.Aside, [.. side]).Class("today-side")).Class("today-grid")).Class("today-wrap"));
        if (_open is { } entry) page.Add(ItemPanel.Build(entry, _canWrite, _next, _next + (_next.Contains('?') ? "&" : "?") + "panel=" + entry.Item.Id.ToString("D")));
    }
}
