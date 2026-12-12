using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Eingang (slice C of docs/PLAN-daily-use.md, docs/ARCHITECTURE.md section 7): the open items that have no day and no area yet, newest first, in the rows of Today (<see cref="TodayTable.Columns"/>). One service call
/// (<see cref="ReadInbox"/>, one batch); what another person keeps private never comes (the one visibility condition). The menu's Eingang badge is its count.
/// </summary>
// PERF-04: up to 50 rows at about 1 kB a row
[Budget(Kb = 100)]
[Page("/inbox", "items.read")]
public sealed class InboxPage(ReadInbox read, ReadItem readOne, TodoBadges badges, ReadRowExtras readExtras, ReadToday readToday) : Page
{
    private InboxView _view = new([], 0);
    private bool _canWrite;
    private CaptureWords _words = CaptureWords.None;
    private ItemView? _open;
    private RowLabels _labels = RowLabels.None;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var extras = await RowLabels.Read(c, readExtras, _view.Rows.Select(i => i.Id), words: _canWrite);
        _labels = RowLabels.Of(extras.Labels);
        _words = extras.Words;
        badges.SetInbox(c.Caller?.UserId ?? Guid.Empty, _view.Total);
        await badges.Ensure(c, readToday);      // Heute's count too, after a change in place or a delete
        if (c.QueryGuid(TablePanel<TodayRow>.Query) is { } openId && await c.Run(readOne, openId) is { Ok: true } one) _open = one.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("inbox.title").Layout("stack");
        var main = new List<IComponent> { new El(Tag.P, new T("inbox.sub")).Class("muted").Class("day-line") };
        if (_canWrite) { main.Add(new CaptureBar(Form, "/")); main.Add(new AddBar("/", _words)); }      // the capture leads to Today, where its toast says what, when and where
        if (_view.Rows.Length > 0)
        {
            // an item here has no day: the rows' day column says "–" (day = today) and the state "planned" (a due day after that "today")
            var today = DateOnly.MinValue;
            var rows = _view.Rows.Select(i => new TodayRow(i, DateOnly.MaxValue, 0, null)).ToArray();
            var openId = _open?.Item.Id;
            // the look of Today's rows (F16): the same card with its group head and the same table
            main.Add(new El(Tag.Div, new El(Tag.Section,
                new El(Tag.Div, new El(Tag.Span, new T("inbox.title")), new El(Tag.Span, new Text(_view.Total.ToString(System.Globalization.CultureInfo.InvariantCulture))).Class("count")).Class("today-group-head"),
                new Table<TodayRow>(rows, TodayTable.Columns(today, today, "/inbox", _labels), "inbox.empty.title")
                {
                    LabelKey = "inbox.title",
                    Explorer = true,
                    Key = "inbox",
                    Panel = TodayTable.Panel("/inbox", openId),
                }).Class("today-group").Class("first").Class("plain")).Class("today-groups"));
            if (_view.Total > _view.Rows.Length) main.Add(new Notice("warn", new T("today.capped")));
        }
        else main.Add(new EmptyState(Ic.Inbox, "inbox.empty.title", "inbox.empty.text", _canWrite ? "/items/new?kind=task" : null, "items.new"));
        page.Add(new El(Tag.Div, [.. main]).Class("today-wrap").Class("up-wrap"));
        if (_open is { } entry) page.Add(ItemPanel.Build(entry, _canWrite, "/inbox", "/inbox?panel=" + entry.Item.Id.ToString("D")));
    }
}
