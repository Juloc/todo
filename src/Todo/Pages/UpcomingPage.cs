using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Demnächst (slice C of docs/PLAN-daily-use.md, docs/ARCHITECTURE.md section 7): the week of the first day as a strip, then the next 14 days as day groups ("11. Dez. · Heute · Freitag"), each with its open items (a chore's
/// next occurrence too) in the rows of Today (<see cref="TodayTable.Columns"/>), and under each of the first seven days the link "Aufgabe hinzufügen" that opens the new-item form with that day set. <c>?day=</c> moves the
/// window. One service call (one batch); no script. The menu's badges (Heute, Demnächst, Eingang) come from what the call read.
/// </summary>
// PERF-04: up to 50 rows a day over 14 days at about 1 kB a row, so the page may write 160 kB
[Budget(Kb = 160)]
[Page("/upcoming", "items.read")]
public sealed class UpcomingPage(ReadUpcoming read, ReadItem readOne, TodoBadges badges, ReadRowExtras readExtras) : Page
{
    private UpcomingView _view = new(default, default, [], [], 0, 0, false);
    private int _inbox;
    private bool _canWrite;
    private CaptureWords _words = CaptureWords.None;
    private string _next = "/upcoming";
    private ItemView? _open;
    private RowLabels _labels = RowLabels.None;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, new UpcomingQuery(Days.Parse(c.Query("day"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var extras = await RowLabels.Read(c, readExtras, _view.Days.SelectMany(d => d.Rows).Select(r => r.Item.Id), words: _canWrite);
        _labels = RowLabels.Of(extras.Labels);
        _words = extras.Words;
        _inbox = _view.Inbox;
        badges.Set(c.Caller?.UserId ?? Guid.Empty, _inbox, _view.TodayOpen);
        _next = _view.Start == _view.Today ? "/upcoming" : "/upcoming?day=" + Days.Text(_view.Start);
        if (c.QueryGuid(TablePanel<TodayRow>.Query) is { } openId && await c.Run(readOne, openId) is { Ok: true } one) _open = one.Value;
    }

    private static StripDay[] Week(PlanDay[] strip)
    {
        var days = new StripDay[strip.Length];
        for (var k = 0; k < days.Length; k++)
        {
            var d = strip[k];
            days[k] = new StripDay(new DayHead(Recurrence.DayBit(d.Day) + 1, d.Day.Day, d.IsToday), d.Due, d.IsShown, "/upcoming?day=" + Days.Text(d.Day));
        }
        return days;
    }

    public override void Define(PageBody page)
    {
        page.Title("up.title").Layout("stack");
        var main = new List<IComponent>
        {
            new El(Tag.P, new RangeLine(_view.Start, UpcomingPlan.Span)).Class("muted").Class("day-line"),
            new WeekStrip("up.week_label", Week(_view.Strip)),
        };
        if (_canWrite) { main.Add(new CaptureBar(Form, "/")); main.Add(new AddBar("/", _words)); }      // the capture leads to Today, where its toast says what, when and where
        if (_view.Capped) main.Add(new Notice("warn", new T("today.capped")));
        var days = new List<IComponent>();
        var openId = _open?.Item.Id;
        for (var k = 0; k < _view.Days.Length; k++)
        {
            var day = _view.Days[k];
            var withAdd = _canWrite && k < 7;
            if (day.Rows.Length == 0 && !withAdd) continue;
            var parts = new List<IComponent> { new DayHeading(day.Day, _view.Today) };
            if (day.Rows.Length > 0)
                parts.Add(new El(Tag.Div, new Table<TodayRow>(day.Rows, TodayTable.Columns(_view.Today, day.Day, _next, _labels), "today.empty.title")
                {
                    LabelKey = "up.table",
                    Explorer = true,
                    Key = "upcoming",
                    Panel = new TablePanel<TodayRow>("/items/", "/panel", static r => r.Item.Id) { IsOpen = r => r.Item.Id == openId },
                }).Class("today-group").Class("later"));
            if (withAdd) parts.Add(new AddDay(day.Day));
            days.Add(new El(Tag.Section, [.. parts]).Class("up-day"));
        }
        if (days.Count == 0) days.Add(new EmptyState(Ic.Clock, "up.empty.title", "up.empty.text", null, null));
        main.Add(new El(Tag.Div, [.. days]).Class("up-days"));
        // the next window: this one's last day and one more
        main.Add(new El(Tag.P, new MoreDays(_view.Start.AddDays(UpcomingPlan.Span))).Class("up-more"));
        page.Add(new El(Tag.Div, [.. main]).Class("today-wrap").Class("up-wrap"));
        if (_open is { } entry) page.Add(ItemPanel.Build(entry, _canWrite, _next, _next + (_next.Contains('?') ? "&" : "?") + "panel=" + entry.Item.Id.ToString("D")));
    }
}

/// <summary>"11. Dez. – 24. Dez." under the title: the days the page shows.</summary>
internal sealed class RangeLine(DateOnly start, int span) : IComponent
{
    public void Write(ref Html h)
    {
        h.ShortDate(start);
        h.Text(" – ");
        h.ShortDate(start.AddDays(span - 1));
    }
}

/// <summary>The head of a day group in the person's language: "11. Dez. · Heute · Freitag" (today and tomorrow named, every other day only with its weekday).</summary>
internal sealed class DayHeading(DateOnly day, DateOnly today) : IComponent
{
    public static readonly string[] Weekdays = ["up.wd.1", "up.wd.2", "up.wd.3", "up.wd.4", "up.wd.5", "up.wd.6", "up.wd.7"];
    private static readonly string[] Months = ["fmt.month.1", "fmt.month.2", "fmt.month.3", "fmt.month.4", "fmt.month.5", "fmt.month.6", "fmt.month.7", "fmt.month.8", "fmt.month.9", "fmt.month.10", "fmt.month.11", "fmt.month.12"];

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("up-dayh"u8);
        h.Open(Tag.Time); h.Set(Attr.Of("datetime"), Days.Text(day)); h.T("up.dnum", [("d", day.Day)]); h.Text(" "); h.T(Months[day.Month - 1]); h.Close(Tag.Time);
        h.Open(Tag.Span);
        if (day == today) { h.Text("· "); h.T("fmt.today"); h.Text(" "); }
        else if (day == today.AddDays(1)) { h.Text("· "); h.T("fmt.tomorrow"); h.Text(" "); }
        h.Text("· "); h.T(Weekdays[Recurrence.DayBit(day)]);
        h.Close(Tag.Span);
        h.Close(Tag.Div);
    }
}

/// <summary>"Aufgabe hinzufügen" under a day: the new-item form of its own address with that day set (<c>/items/new?kind=task&amp;day=…</c>).</summary>
internal sealed class AddDay(DateOnly day) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Class("up-add"u8); h.Set(Attr.Href, "/items/new?kind=task&day=" + Days.Text(day));
        Icon.Write(ref h, Ic.Plus);
        h.T("up.add");
        h.Close(Tag.A);
    }
}

/// <summary>The link to the 14 days after this window.</summary>
internal sealed class MoreDays(DateOnly start) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Set(Attr.Href, "/upcoming?day=" + Days.Text(start));
        h.T("up.more");
        h.Close(Tag.A);
    }
}
