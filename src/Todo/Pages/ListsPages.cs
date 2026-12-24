using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Eingang, Heute, Demnächst and Alle (docs/ARCHITECTURE.md, section 7): one component for the four. The title, the tabs Tag, Bereich and Person (links, <c>?by=</c>), the base's filter bar (search, person, area, label), the AI's week card
/// while there is one, and the rows in columns (<see cref="Columns"/>) with "Erledigt" under them. A column's "+" opens the quick-add sheet with its day, area or person. A tick swaps the columns in place, with "Undo"; a row opens the
/// task's window (<see cref="WindowPage"/>). One service call for the rows (<see cref="ReadBoard"/>, one batch), the week card and, after a capture, the line of what was added.
/// </summary>
// PERF-04: up to 300 rows, each with its tick's form and token, at about 1.3 kB
public abstract class ListsPage(string view, string path, ReadBoard read, ReadItemRow readRow, TodoBadges badges, TextCatalog texts) : Page
{
    private BoardView _board = new(default, default, [], false, [], [], [], [], [], 0, 0);
    private BoardGroup[] _groups = [];
    private GroupBy _by;
    private string _query = "";
    private Guid[] _persons = [], _areas = [], _labels = [];
    private bool _canWrite;
    private Guid _me;
    private IComponent? _added;            // ?added=<id>: the item the sheet just made, said in the toast
    private AiToday _ai = new(false, null);
    private string _dayTitle = "";

    /// <summary>The week card and the AI's entry point, which only Heute has.</summary>
    protected virtual ValueTask<AiToday> Ai(PageContext c) => ValueTask.FromResult(new AiToday(false, null));

    private bool Filtered => _query.Length > 0 || _persons.Length > 0 || _areas.Length > 0 || _labels.Length > 0;
    private bool Shown => view == "today" && _board.Day != _board.Today;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _me = c.Caller?.UserId ?? Guid.Empty;
        _by = c.Query("by") switch { "area" => GroupBy.Area, "person" => GroupBy.Person, _ => GroupBy.Day };
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        _persons = Ids(c.QueryAll("person"));
        _areas = Ids(c.QueryAll("area"));
        _labels = Ids(c.QueryAll("label"));
        var result = await c.Run(read, new BoardQuery(view, _query.Length == 0 ? null : _query, _persons, _areas, _labels, view == "today" ? Days.Parse(c.Query("day")) : null));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _board = result.Value;
        _groups = BoardGroups.Of(_board.Rows, _by, view, _board.Today, _board.Day, _query.Length > 0, _board.Areas, _board.People, _me);
        badges.Set(_me, _board.Inbox, _board.TodayOpen);
        if (!Shown) _ai = await Ai(c);
        else
        {
            Span<char> b = stackalloc char[Format.BufferSize];
            _dayTitle = new string(b[..Format.ShortDate(b, _board.Day, _board.Today, texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage).Format)]);
        }
        if (_canWrite) _added = await CapturedLine.Read(c, readRow);
    }

    private static Guid[] Ids(string[] values) => [.. values.Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct().Take(50)];

    /// <summary>The list's address with its search, filters and day, grouped by <paramref name="by"/>.</summary>
    private string Address(GroupBy by)
    {
        var parts = new List<string>();
        if (by != GroupBy.Day) parts.Add("by=" + by.ToString().ToLowerInvariant());
        if (Shown) parts.Add("day=" + Days.Text(_board.Day));
        if (_query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(_query));
        foreach (var p in _persons) parts.Add("person=" + p.ToString("D"));
        foreach (var a in _areas) parts.Add("area=" + a.ToString("D"));
        foreach (var l in _labels) parts.Add("label=" + l.ToString("D"));
        return parts.Count == 0 ? path : path + "?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        var here = Address(_by);
        if (Shown) page.TitleOf(_dayTitle); else page.Title(view switch { "inbox" => "inbox.title", "next" => "up.title", "all" => "items.title", _ => "today.title" });
        page.HeadTabs(new Capsule("board.by",
            new NavLink(Address(GroupBy.Day), "board.by.day", _by == GroupBy.Day),
            new NavLink(Address(GroupBy.Area), "board.by.area", _by == GroupBy.Area),
            new NavLink(Address(GroupBy.Person), "board.by.person", _by == GroupBy.Person)));
        page.Add(Filters());
        // parts a tick swaps: the card (it goes when its last line is done with) and the columns
        // (the page carries the card's part only where a card can come: an empty part is a gap)
        if (_canWrite && (_ai.Available || _ai.Card is not null)) page.Add(new SwapPart("week-card", new El(Tag.Div, _ai.Card is { } entries ? [new WeekCardPart(entries, here)] : [])));
        if (_board.Capped) page.Add(new Notice("warn", new T("today.capped")));
        page.Add(new SwapPart("board", _groups.Length > 0 ? new Columns(_board, _groups, _by, here, _me, _canWrite) : Empty()));
        if (_added is not null) page.Add(_added);
        if (!_canWrite) return;
        page.Add(new QuickAdd(here, new CaptureWords([.. _board.Areas.Select(a => new CaptureArea(a.Id, a.Name, a.Household))], [.. _board.People.Select(p => new CapturePerson(p.Id, p.Name))], _board.Labels)));      // outside the swapped parts
        List<IComponent> actions = [QuickAdd.Opener()];
        if (_ai.Available) actions.Add(new LinkButton("/ai/new", "tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    private FilterBar Filters()
    {
        List<(string, string)> keep = [];
        if (_by != GroupBy.Day) keep.Add(("by", _by.ToString().ToLowerInvariant()));
        if (Shown) keep.Add(("day", Days.Text(_board.Day)));
        var people = _board.People.Select(p => new Choice(p.Id.ToString("D"), "", Text: p.Name)).Append(new Choice(Guid.Empty.ToString("D"), "row.household")).ToArray();
        var filters = new List<FilterItem>
        {
            FilterItem.Multi("person", "board.f.person", people, [.. _persons.Select(p => p.ToString("D"))]),
            FilterItem.Multi("area", "items.filter.area", [.. _board.Areas.Select(a => new Choice(a.Id.ToString("D"), "", Text: a.Name))], [.. _areas.Select(a => a.ToString("D"))]),
        };
        if (_board.Labels.Length > 0)
            filters.Add(FilterItem.Multi("label", "items.filter.label", [.. _board.Labels.Select(l => new Choice(l.Id.ToString("D"), "", Text: l.Name))], [.. _labels.Select(l => l.ToString("D"))]));
        return new FilterBar("board.search", path, [.. filters]) { SearchValue = _query, SearchPlaceholderKey = "board.search", Keep = keep, Strip = true };
    }

    private IComponent Empty()
    {
        if (Filtered) return new EmptyState(Ic.Search, "items.none.title", "items.none.text", path, "items.none.clear");
        var make = _canWrite ? "/items/new" : null;
        return view switch
        {
            "inbox" => new EmptyState(Ic.Inbox, "inbox.empty.title", "inbox.empty.text", make is null ? null : make + "?kind=task", "items.new"),
            "next" => new EmptyState(Ic.Clock, "up.empty.title", "up.empty.text", null, null),
            "all" => new EmptyState(Ic.List, "items.empty.title", "items.empty.text", make, "items.new"),
            _ => _board.Day < _board.Today ? new EmptyState(Ic.CheckCircle, "today.past.title", "today.past.text", make, "items.new") : new EmptyState(Ic.CheckCircle, "today.empty.title", "today.empty.text", make, "items.new"),
        };
    }
}

/// <summary>Heute: what is late, today and tomorrow and what was done today; <c>?day=</c> shows another day (due and done). Its card is the AI's week card.</summary>
[Budget(Kb = 450, Calls = 4, Trips = 5)]
[Page("/", "items.read")]
public sealed class TodayPage(ReadBoard read, ReadItemRow readRow, TodoBadges badges, TextCatalog texts, ReadWeekCard readAi) : ListsPage("today", "/", read, readRow, badges, texts)
{
    // the AI's part (milestone 5): its entry point and this week's card; a failure here never takes Today with it
    protected override async ValueTask<AiToday> Ai(PageContext c) => (await c.Run(readAi, new None())) is { Ok: true } ai ? ai.Value : await base.Ai(c);
}

/// <summary>Eingang: what has no day and no area yet.</summary>
[Budget(Kb = 450, Calls = 4, Trips = 5)]
[Page("/inbox", "items.read")]
public sealed class InboxPage(ReadBoard read, ReadItemRow readRow, TodoBadges badges, TextCatalog texts) : ListsPage("inbox", "/inbox", read, readRow, badges, texts);

/// <summary>Demnächst: from tomorrow on, the first seven days each a column.</summary>
[Budget(Kb = 450, Calls = 4, Trips = 5)]
[Page("/upcoming", "items.read")]
public sealed class UpcomingPage(ReadBoard read, ReadItemRow readRow, TodoBadges badges, TextCatalog texts) : ListsPage("next", "/upcoming", read, readRow, badges, texts);

/// <summary>Alle: every open item and what was done today.</summary>
[Budget(Kb = 450, Calls = 4, Trips = 5)]
[Page("/items", "items.read")]
public sealed class ItemsPage(ReadBoard read, ReadItemRow readRow, TodoBadges badges, TextCatalog texts) : ListsPage("all", "/items", read, readRow, badges, texts);
