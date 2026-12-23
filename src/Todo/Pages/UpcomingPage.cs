using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Demnächst (slice C of docs/PLAN-daily-use.md, docs/ARCHITECTURE.md section 7): the week of the first day as a strip, then the next 14 days as day groups ("Fr. 11. Dez. · Heute"), each with its open items (a chore's
/// next occurrence too) in the rows of Today (<see cref="TodayTable.Columns"/>), and in the head of each day shown the "+", "Aufgabe hinzufügen" that opens the new-item form with that day set. <c>?day=</c> moves the
/// window. One service call (one batch); no script. The menu's badges (Heute, Demnächst, Eingang) come from what the call read.
/// </summary>
// PERF-04 (2026-12-23: every row also carries the icons to move and delete, each with its own token): up to 50 rows a day over 14 days at about 1 kB a row, so the page may write 160 kB
[Budget(Kb = 300)]
[Page("/upcoming", "items.read")]
public sealed class UpcomingPage(ReadUpcoming read, TodoBadges badges, ReadRowExtras readExtras) : Page
{
    private UpcomingView _view = new(default, default, [], [], 0, 0, false);
    private int _inbox;
    private bool _canWrite;
    private CaptureWords _words = CaptureWords.None;
    private string _next = "/upcoming";
    private RowLabels _labels = RowLabels.None;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, new UpcomingQuery(Days.Parse(c.Query("day"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var extras = await RowLabels.Read(c, readExtras, _view.Days.SelectMany(d => d.Rows).Select(r => r.Item.Id), words: _canWrite);
        _labels = RowLabels.Of(extras.Labels, extras.Slots);
        _words = extras.Words;
        _inbox = _view.Inbox;
        badges.Set(c.Caller?.UserId ?? Guid.Empty, _inbox, _view.TodayOpen);
        _next = _view.Start == _view.Today ? "/upcoming" : "/upcoming?day=" + Days.Text(_view.Start);
    }

    public override void Define(PageBody page)
    {
        page.Title("up.title").Layout("stack");
        var main = new List<IComponent>
        {
            new El(Tag.P, new RangeLine(_view.Start, UpcomingPlan.Span)).Class("muted").Class("day-line").Set(Swap.PartAttr, "day-line"),
            new WeekStrip("up.week_label", Bits.Week(_view.Strip, "/upcoming")),
        };
        if (_canWrite) { main.Add(new CaptureBar(Form, "/")); main.Add(new QuickAdd("/", _words)); }      // the capture leads to Today, where its toast says what, when and where
        // the next window (this one's last day and one more) is a page action, never a button in the list
        var later = new LinkButton("/upcoming?day=" + Days.Text(_view.Start.AddDays(UpcomingPlan.Span)), "up.more", ButtonKind.Tonal) { IconName = Ic.Right };
        page.Add(_canWrite ? QuickAdd.Bar(later) : new ActionBar(null, null, later));
        if (_view.Capped) main.Add(new Notice("warn", new T("today.capped")));
        var groups = new List<TableGroup<TodayRow>>();
        for (var k = 0; k < _view.Days.Length; k++)
        {
            var day = _view.Days[k];
            if (day.Rows.Length == 0 && !(_canWrite && k < 7)) continue;      // the first week stands also when empty; every day shown has its "+"
            // one group a day: the head says the day in words, the "+" at its right opens the new-item form with that day set
            groups.Add(new TableGroup<TodayRow>(Days.Text(day.Day), day.Rows)
            {
                Head = new DayHeading(day.Day, _view.Today),
                Actions = _canWrite ? (ref Html h) => AddDay.Write(ref h, day.Day) : null,
            });
        }
        IComponent body = groups.Count > 0
            ? TodayTable.List(groups, TodayTable.Columns(_view.Today, _view.Today, _next, _labels, TableKind.Upcoming, _view.Days.SelectMany(d => d.Rows).Any(r => r.Item.Time is not null || r.LateDays > 0 || _labels.Slot(r.Item.Id) is not null), TodayTable.AnyFirst(_view.Days.SelectMany(d => d.Rows))), "up.table", "upcoming", _canWrite, _next, "up.empty.title")
            : new EmptyState(Ic.Clock, "up.empty.title", "up.empty.text", null, null);
        main.Add(new El(Tag.Div, body).Class("today-groups").Class("up-days").Set(Swap.PartAttr, "up-days"));
        page.Add(new El(Tag.Div, [.. main]).Class("today-wrap").Class("up-wrap").Class("stack"));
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

/// <summary>The head of a day group in the person's language, one run of text so it never breaks apart: "Wed 23 Dec · Today" (today and tomorrow named).</summary>
internal sealed class DayHeading(DateOnly day, DateOnly today) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span);
        h.ShortDate(day);
        if (day == today) { h.Text(" · "); h.T("fmt.today"); }
        else if (day == today.AddDays(1)) new OnlyWide(new El(Tag.Span, new Text(" · "), new T("fmt.tomorrow"))).Write(ref h);      // a phone has no room for it beside the "+"
        h.Close(Tag.Span);
    }
}

/// <summary>"Aufgabe hinzufügen" in a day's head: a quiet "+" button (the base's) to the new-item form with that day set (<c>/items/new?kind=task&amp;day=…</c>); the words are its name for a screen reader.</summary>
internal static class AddDay
{
    public static void Write(ref Html h, DateOnly day)
    {
        new LinkButton("/items/new?kind=task&day=" + Days.Text(day), "up.add", ButtonKind.Quiet) { IconName = Ic.Plus, IconOnly = true, Mini = true, Dialog = true }.Write(ref h);      // opens as a dialog over the page (decision 483)
    }
}
