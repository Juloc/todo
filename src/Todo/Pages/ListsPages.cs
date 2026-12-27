using System.Globalization;
using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// "Aufgaben": everything the person sees as one board by day (docs/ARCHITECTURE.md, section 7; <see cref="OneList"/>): columns on a computer, one list on a phone that opens at today. The filters stand in the address; the search is the base's.
/// Overdue, later and without a day are cut at <see cref="Stretch"/> rows with "more" (<c>?more=</c>). A tick or a star swaps the board in place.
/// </summary>
// PERF-04: up to 3 x 100 rows, each with its tick's and star's form
[Budget(Kb = 900, Calls = 4, Trips = 5)]
[Page("/", "items.read")]
public class TodayPage(ReadBoard read, ReadItemRow readRow, ReadTidyState readTidy, TodoBadges badges, ReadAiChoice readAi, FamilySize family) : Page
{
    /// <summary>The page's name in the top bar.</summary>
    protected virtual string TitleKey => "nav.tasks";

    public const int Stretch = 100;

    private OneList _list = default!;
    private string _query = "";
    private Guid[] _labels = [];
    private bool _canWrite, _canAreas, _phone;
    private IComponent? _added;
    private AiChoice? _ai;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _canAreas = c.Allows("areas.write");
        _phone = c.Request.Headers["Sec-CH-UA-Mobile"] == "?1";
        var me = c.Caller?.UserId ?? Guid.Empty;
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        var persons = Ids(c.QueryAll("person"));
        var areas = Ids(c.QueryAll("area"));
        _labels = Ids(c.QueryAll("label"));
        var result = await c.Run(read, new BoardQuery(_query.Length == 0 ? null : _query, _labels, areas));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var board = result.Value;
        badges.Set(me, board.Counts);
        family.See(board.People.Length);
        var tidy = new TidyState(null, 0, 0, 0, 0);
        if (_canWrite) tidy = (await c.Run(readTidy, new None())) is { Ok: true } state ? state.Value : tidy;
        _ai = (await c.Run(readAi, new None())) is { Ok: true } ai ? ai.Value : null;
        _list = new OneList
        {
            Board = board, Me = me, CanWrite = _canWrite, Persons = persons, Areas = areas, Labels = _labels, Query = _query,
            Important = c.Query("important") == "1", Inbox = c.Query("show") == "inbox",
            More = [.. c.QueryAll("more")], Tidy = tidy,
        };
        if (_canWrite) _added = await CapturedLine.Read(c, readRow);
    }

    internal static Guid[] Ids(string[] values) => [.. values.Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct().Take(50)];

    public override void Define(PageBody page)
    {
        var board = _list.Board;
        // one area is a page of its own for the person: its name on top, the way back to the areas, and the key that changes it
        var area = _query.Length == 0 && _list.Areas.Length == 1 ? Array.Find(board.Areas, a => a.Id == _list.Areas[0]) : null;
        if (area is not null) page.TitleOf(area.Name).Place("/areas").Back("/areas");
        else if (_list.Inbox) page.Title("list.unsorted_title").Back("/");
        else page.Title(_query.Length > 0 ? "list.found" : TitleKey);
        // one bar with the search and every filter (the base's own, as in every app)
        List<(string, string)> keep = [.. _list.Parts().Where(p => p.Name is not ("q" or "important" or "person" or "area"))];
        List<FilterItem> filters = [FilterItem.Multi("area", "items.filter.area", [.. board.Areas.Where(a => !a.Resting || _list.Areas.Contains(a.Id)).Select(a => new CheckRow(a.Id.ToString("D"), null, _list.Areas.Contains(a.Id), a.Name))]).Sign(Ic.List)];
        if (board.People.Length > 1) filters.Add(FilterItem.Multi("person", "items.filter.person", [.. board.People.OrderByDescending(p => p.Id == _list.Me).Select(p => new CheckRow(p.Id.ToString("D"), null, _list.Persons.Contains(p.Id), p.Name))]).Sign(Ic.User));
        filters.Add(FilterItem.Select("important", "list.weight", [new("", "list.all"), new("1", "list.important")], _list.Important ? "1" : "").Sign("star"));
        // until the base's bar can leave its filter key out of a phone's top bar (asked for there): a phone that says it is one gets the search only
        page.Add(new FilterBar("board.search", "/", _phone ? [] : [.. filters]) { SearchValue = _query, SearchPlaceholderKey = "board.search", Keep = keep, Strip = true });
        if (board.Capped) page.Add(new Notice("warn", new T("today.capped")));
        page.Add(new SwapPart("board", _list));
        if (_canWrite) page.Add(new TidyFiles());
        if (_added is not null) page.Add(_added);
        if (!_canWrite) return;
        // the AI stands in the create window and takes the words typed there; a person who has not switched it on is led to the switch
        IComponent? ai = _ai is not { Configured: true } a ? null
            : a.Available ? new Button("tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark, FormAction = "/ai/new", Wide = true }
            : new LinkButton("/ai/new", "tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark, Wide = true };
        page.Add(new QuickAdd(_list.Here, Words(board), ai));
        IComponent second = area is not null && _canAreas ? new LinkButton("/settings/areas/" + area.Id.ToString("D"), "areas.edit", ButtonKind.Tonal) { IconName = Ic.Edit, Dialog = true } : TidyRow.Opener(_list.Here);
        page.Add(new ActionBar(null, null, QuickAdd.Opener(), second) { Pill = true });
    }

    internal static CaptureWords Words(BoardView b) => new([.. b.Areas.Select(a => new CaptureArea(a.Id, a.Name, a.Household))], [.. b.People.Select(p => new CapturePerson(p.Id, p.Name))], b.Labels);
}

/// <summary>"Personen" of the navigation. Until its tabs are built it shows the same board; <c>/people</c> is the base's page of the accounts, so this has its own address.</summary>
[Budget(Kb = 900, Calls = 4, Trips = 5)]
[Page("/persons", "items.read")]
public sealed class PersonsPage(ReadBoard read, ReadItemRow readRow, ReadTidyState readTidy, TodoBadges badges, ReadAiChoice readAi, FamilySize family) : TodayPage(read, readRow, readTidy, badges, readAi, family)
{
    protected override string TitleKey => "nav.persons";
}

/// <summary>The old places of the menu: their addresses lead into the one list, with what the address asked.</summary>
public abstract class OldListPage(string extra, string fragment = "") : Page
{
    public override ValueTask Load(PageContext c)
    {
        var parts = new List<string>();
        if (extra.Length > 0) parts.Add(extra);
        if (c.Query("q") is { Length: > 0 and <= 100 } q) parts.Add("q=" + Uri.EscapeDataString(q));
        if (c.Query("added") is { } added && Guid.TryParse(added, out var a)) parts.Add("added=" + a.ToString("D"));
        foreach (var name in new[] { "person", "area", "label" })
            foreach (var id in TodayPage.Ids(c.QueryAll(name))) parts.Add(name + "=" + id.ToString("D"));
        c.Redirect((parts.Count == 0 ? "/" : "/?" + string.Join('&', parts)) + fragment);
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}

[Page("/inbox", "items.read")]
public sealed class InboxPage() : OldListPage("show=inbox");

[Page("/upcoming", "items.read")]
public sealed class UpcomingPage() : OldListPage("", "#later");

[Page("/items", "items.read")]
public sealed class ItemsPage() : OldListPage("");

/// <summary>The star of a row: a post, then back to the list.</summary>
[Page("/items/{id:guid}/star", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class StarPage(SetImportant set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(set, new ImportantInput(id, form.Get("on") == "1"));
        return result.Ok ? PageResult.Redirect(Back.To(Back.Next(c, form), id)) : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) { }
}

/// <summary>"Ablegen" of the task's window, and its Undo (<c>?undo=1</c>).</summary>
[Page("/items/{id:guid}/archive", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class ArchivePage(SetArchived set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var undo = c.Query("undo") == "1";
        var result = await c.Run(set, new ArchiveInput(id, !undo));
        if (!result.Ok) return PageResult.From(result.Error!);
        var back = Back.Path(Back.Next(c, form), "/");
        return PageResult.Redirect(back, "hint.saved", null, undo ? null : new HintAction("/items/" + id.ToString("D") + "/archive?undo=1&next=" + Uri.EscapeDataString(back), "common.undo", Post: true));
    }

    public override void Define(PageBody page) { }
}
