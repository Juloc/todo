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
/// the base's hint "Done" and its link "Undo" (a button that posts the removal); with script (the base's post and swap) the tick and its undo update the page where it is.
/// </summary>
// PERF-04 (2026-12-23: every row also carries the icons to move and delete, each with its own token): up to 50 rows in each of three groups (late and due, done, for others) at about 1 kB a row: the tick's form, the columns of a computer and the second line of a phone (the same facts twice, A11 and C7), so the page may write 160 kB
// the rows' labels and the sheet's words are one more trip (ReadRowExtras), so the page may make four trips
[Budget(Kb = 260, Trips = 4)]
[Page("/", "items.read")]
public sealed class TodayPage(ReadToday read, ReadWeekCard readAi, ReadItemRow readRow, TodoBadges badges, ReadRowExtras readExtras, TextCatalog texts) : Page
{
    private TodayView _view = new(default, default, [], [], 0, false, [], 0);
    private bool _canWrite;
    private CaptureWords _words = CaptureWords.None;
    private string _dayTitle = "";
    private string _next = "/";
    private AiToday _ai = new(false, null);
    private IComponent? _added;            // ?added=<id>: the item the capture line just made, for the line under the field
    private RowLabels _labels = RowLabels.None;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, new TodayQuery(Days.Parse(c.Query("day"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var extras = await RowLabels.Read(c, readExtras, _view.Rows.Concat(_view.Others).Where(r => r.Done is null).Select(r => r.Item.Id), words: _canWrite);      // the rows' labels and the sheet's words in one call
        _labels = RowLabels.Of(extras.Labels, extras.Slots);
        _words = extras.Words;
        if (_view.Day == _view.Today) badges.Set(c.Caller?.UserId ?? Guid.Empty, _view.Inbox, _view.Open);
        _next = _view.Day == _view.Today ? "/" : "/?day=" + Days.Text(_view.Day);
        _dayTitle = DayTitle(texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage).Format);
        // the AI's part (milestone 5): its entry point and this week's card; a failure here never takes Today with it
        if (_view.Day == _view.Today && (await c.Run(readAi, new Base.Service.None())) is { Ok: true } ai) _ai = ai.Value;
        if (_canWrite) _added = await CapturedLine.Read(c, readRow);
    }

    /// <summary>Another day is named by its date.</summary>
    private string DayTitle(FormatSpec format)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.ShortDate(b, _view.Day, _view.Today, format)]);
    }

    /// <summary>
    /// UI rule A11: on a computer the page uses the whole content area. Left the main column (the capture line and the items as one table with its groups), right the side column (the week, the weekly card, the numbers);
    /// on a phone the two stand under each other and the table's rows have two lines (C7).
    /// </summary>
    public override void Define(PageBody page)
    {
        var isToday = _view.Day == _view.Today;
        (isToday ? page.Title("today.title") : page.TitleOf(_dayTitle)).Layout("stack");
        var late = _view.Rows.Where(r => r.Done is null && r.LateDays > 0).ToArray();
        var due = _view.Rows.Where(r => r.Done is null && r.LateDays == 0).ToArray();
        var done = _view.Rows.Where(r => r.Done is not null).ToArray();
        var lateCount = late.Length;

        var main = new List<IComponent>();
        main.Add(new El(Tag.P, new DayLine(_view.Day, _view.Today, _view.Open, lateCount)).Class("muted").Class("day-line").Set(Swap.PartAttr, "day-line"));
        if (_canWrite && isToday) { main.Add(new CaptureBar(Form, "/")); main.Add(new QuickAdd("/", _words)); page.Add(QuickAdd.Bar([QuickAdd.FullForm(), .. _ai.Available ? (IComponent[])[new LinkButton("/ai/new", "tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark }] : []])); }
        if (_added is not null) main.Add(_added);
        if (_view.Capped) main.Add(new Notice("warn", new T("today.capped")));
        var groups = new List<TableGroup<TodayRow>>();
        void Add(string key, TodayRow[] rows) { if (rows.Length > 0) groups.Add(TodayTable.Group(key, rows)); }
        Add("today.g.late", late);
        Add(isToday ? "today.g.today" : "today.g.day", due);
        Add("today.g.done", done);
        // what is another person's turn stays on the page as a group of the table: nothing of the household is hidden (owner, 2026-12-04)
        Add("today.others", _view.Others);
        IComponent body = groups.Count > 0 ? TodayTable.Groups(groups, _view.Today, _view.Day, _next, _canWrite, _labels) :
            new EmptyState(Ic.CheckCircle, _view.Day < _view.Today ? "today.past.title" : "today.empty.title", _view.Day < _view.Today ? "today.past.text" : "today.empty.text",
                _canWrite ? "/items/new" : null, "items.new");
        main.Add(new El(Tag.Div, body).Class("today-groups").Set(Swap.PartAttr, "today-groups"));
        var side = new List<IComponent>
        {
            new Card("today.week", new WeekStrip("today.week_label", Bits.Week(_view.Strip, "/"))),
        };
        if (_canWrite && _ai.Card is { } card) side.Add(new WeekCardPart(card, "/"));
        page.Add(new El(Tag.Div, new El(Tag.Div, new El(Tag.Div, [.. main]).Class("today-main"), new El(Tag.Aside, [.. side]).Class("today-side").Set(Swap.PartAttr, "today-side")).Class("today-grid")).Class("today-wrap"));
    }
}
