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
/// The page of the board, the same for the list, "Bereiche" and "Personen" (docs/ARCHITECTURE.md, section 7; <see cref="OneList"/>): one bar with the search and the filters, the board, the key for a new task and "Aufräumen".
/// The filters and the chosen tab stand in the address. A tick or a star swaps the part "board" in place. With the filter "Status" on "Erledigt" (<c>?show=done</c>) the same page shows what is done in the same place (<see cref="DoneList"/>).
/// </summary>
public abstract class BoardPage(ReadBoard read, ReadDone readDone, ReadItemRow readRow, ReadTidyState readTidy, TodoBadges badges, ReadAiChoice readAi, FamilySize family, LastView last) : Page
{
    public const int Stretch = 100;

    private protected string Query = "";
    private protected bool CanWrite, Important, Done, Rest;
    private DoneView? _done;
    private DoneCursor? _after;
    private protected Guid[] Persons = [], Areas = [], Labels = [];
    private protected BoardView Board = default!;
    private protected OneList List = default!;
    private protected Guid Me;
    private protected string? Tab;
    private protected TidyState Tidy = new(null, 0, 0, 0, 0);
    private protected HashSet<string> More = [];
    private IComponent? _added;
    private AiChoice? _ai;

    private protected bool AiAvailable => _ai is { Available: true };

    private protected abstract string Path { get; }

    private protected abstract string TitleKey { get; }

    /// <summary>The board of this page, once the rows are read.</summary>
    private protected abstract OneList Make();

    /// <summary>What a page reads of the person before it makes its board.</summary>
    private protected virtual ValueTask Prepare(PageContext c, LastView last, bool phone) => ValueTask.CompletedTask;

    /// <summary>What stands under the bar.</summary>
    private protected virtual void Body(PageBody page) => page.Add(new SwapPart("board", Shown));

    /// <summary>The open tasks, or what is done, in the same place.</summary>
    private protected IComponent Shown => _done is null ? List
        : new DoneList(_done, Me, CanWrite, List.Here, List.Filtered || List.Tab is not null) { HideArea = List.HideArea, HidePerson = List.HidePerson };

    /// <summary>What is done, as this view asks it: the filters and the search, and what the tab says.</summary>
    private protected virtual DoneQuery AskDone() => new(Query.Length == 0 ? null : Query, Areas, Persons, _after, Labels, Important);

    public override async ValueTask Load(PageContext c)
    {
        CanWrite = c.Allows("items.write");
        // only which last view is remembered asks the device; what a page shows depends on its width (app.css)
        var phone = LastView.IsPhone(c);
        if (await last.Reopen(c, phone) is { } where) { c.Redirect(where); return; }
        Me = c.Caller?.UserId ?? Guid.Empty;
        Query = (c.Query("q") ?? "").Trim();
        if (Query.Length > 100) Query = Query[..100];
        Persons = Ids(c.QueryAll("person"));
        Areas = Ids(c.QueryAll("area"));
        Labels = Ids(c.QueryAll("label"));
        Important = c.Query("important") == "1";
        Tab = c.Query("t") is { Length: > 0 and <= 36 } t ? t : null;
        Done = c.Query("show") == "done";
        Rest = c.Query("show") == "rest";
        _after = DoneCursor.Parse(c.Query("after"));
        More = [.. c.QueryAll("more")];
        // a resting area's tasks are read only for the tab of that area
        var result = await c.Run(read, new BoardQuery(Query.Length == 0 ? null : Query, Labels, Guid.TryParse(Tab, out var opened) ? [.. Areas, opened] : Areas, Rest));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        Board = result.Value;
        // nothing rests any more: what is open
        if (Rest && !Board.Areas.Any(a => a.Resting)) { c.Redirect(Path); return; }
        badges.Set(Me, Board.Counts);
        family.See(Board.People.Length);
        if (CanWrite && !Done && !Rest) Tidy = (await c.Run(readTidy, new None())) is { Ok: true } state ? state.Value : Tidy;
        _ai = (await c.Run(readAi, new None())) is { Ok: true } ai ? ai.Value : null;
        await Prepare(c, last, phone);
        List = Make();
        if (Done)
        {
            var done = await c.Run(readDone, AskDone());
            if (!done.Ok) { c.Fail(done.Error!); return; }
            _done = done.Value;
        }
        await last.Remember(c, phone, List.Tab is null ? Path : Path + "?t=" + List.Tab, Path == "/persons" ? List.Tab : null);
        if (CanWrite) _added = await CapturedLine.Read(c, readRow);
    }

    /// <summary>A board of this page with the filters of the address.</summary>
    private protected OneList Start(Func<BoardRow, bool>? only = null, IReadOnlyList<OneList.Group>? groups = null, bool hideArea = false, bool hidePerson = false, string? tab = null) => new()
    {
        Board = Board, Me = Me, CanWrite = CanWrite, Persons = Persons, Areas = Areas, Labels = Labels, Query = Query, Important = Important,
        More = More, Tidy = Tidy, ShowDone = Done, ShowRest = Rest, Path = Path, Tab = tab, Only = only, Groups = groups, HideArea = hideArea, HidePerson = hidePerson,
    };

    /// <summary>Where a tab of "Bereiche" or "Personen" leads (null: the page alone); "Status" stays as chosen.</summary>
    private protected string TabHref(string? tab) =>
        OneList.Address(Path, new[] { ("t", tab), ("show", Done ? "done" : Rest ? "rest" : null) }.Where(p => p.Item2 is not null).Select(p => (p.Item1, p.Item2!)));

    internal static Guid[] Ids(string[] values) => [.. values.Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct().Take(50)];

    public override void Define(PageBody page)
    {
        page.Title(Query.Length > 0 ? "list.found" : TitleKey);
        // one bar with the search and every filter the tabs do not say already (the base's own, as in every app)
        var byArea = Path == "/areas";
        var byPerson = Path == "/persons";
        List<(string, string)> keep = [.. List.Parts().Where(p => p.Name is not ("q" or "important" or "show") && (p.Name != "person" || byPerson) && (p.Name != "area" || byArea))];
        List<FilterItem> filters = [];
        if (!byArea) filters.Add(AreaFilter(Board.Areas.Where(a => Done || a.Resting == Rest || Areas.Contains(a.Id)), Areas));
        if (!byPerson && Board.People.Length > 1) filters.Add(PersonFilter(Board.People, Persons, Me));
        filters.Add(FilterItem.Select("important", "list.weight", [new("", "list.all"), new("1", "list.important")], Important ? "1" : "").Sign("star"));
        // what rests is found here too, once there is a resting area
        List<Choice> status = [new("", "list.open"), new("done", "done.title")];
        if (Board.Areas.Any(a => a.Resting)) status.Add(new("rest", "areas.rest"));
        filters.Add(FilterItem.Select("show", "list.status", [.. status], Done ? "done" : Rest ? "rest" : "").Sign(Ic.Check));
        // below 900 px the top bar holds search, new, the bell and the profile: app.css hides the filter key and "Aufräumen" there (the base cannot leave them out of a phone's bar yet),
        // and the search key opens one panel with the search and these filters
        page.Add(new FilterBar("board.search", Path, [.. filters]) { SearchValue = Query, SearchPlaceholderKey = "board.search", Keep = keep, Strip = true });
        if (Board.Capped) page.Add(new Notice("warn", new T("today.capped")));
        // the way out of that panel on a phone: the rest of the screen, and the cross at its corner (app.css). "#closed" is no place of the page: nothing is the target any more and nothing scrolls
        page.Add(new El(Tag.A).Class("tdb-shut").Set(Attr.Href, "#closed").Set(Attr.Tabindex, "-1").Set(Attr.AriaHidden, "true"));
        page.Add(new El(Tag.Div, new LinkButton("#closed", "common.close", ButtonKind.Quiet) { IconName = Ic.X, IconOnly = true }).Class("tdb-x"));
        Body(page);
        if (CanWrite) page.Add(new TidyFiles());
        if (_added is not null) page.Add(_added);
        if (!CanWrite) return;
        // the AI stands in the create window and takes the words typed there; a person who has not switched it on is led to the switch
        IComponent? ai = _ai is not { Configured: true } a ? null
            : a.Available ? new Button("tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark, FormAction = "/ai/new", Wide = true }
            : new LinkButton("/ai/new", "tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark, Wide = true };
        page.Add(new QuickAdd(List.Here, Words(Board), ai));
        // every act of the page stands here and nowhere else: a computer's pill, on a phone the "+" and the dots of the top bar
        page.Add(new ActionBar(null, null, [QuickAdd.Opener(), TidyRow.Opener(List.Here), .. Acts()]) { Pill = true });
    }

    /// <summary>What else can be done on this page, after the new task and "Aufräumen".</summary>
    private protected virtual IEnumerable<IComponent> Acts() => [];

    internal static FilterItem AreaFilter(IEnumerable<BoardArea> areas, Guid[] chosen) =>
        FilterItem.Multi("area", "items.filter.area", [.. areas.Select(a => new CheckRow(a.Id.ToString("D"), null, chosen.Contains(a.Id), a.Name))]).Sign(Ic.List);

    internal static FilterItem PersonFilter(PersonRow[] people, Guid[] chosen, Guid me) =>
        FilterItem.Multi("person", "items.filter.person", [.. people.OrderByDescending(p => p.Id == me).Select(p => new CheckRow(p.Id.ToString("D"), null, chosen.Contains(p.Id), p.Name))]).Sign(Ic.User);

    internal static CaptureWords Words(BoardView b) => new([.. b.Areas.Select(a => new CaptureArea(a.Id, a.Name, a.Household))], [.. b.People.Select(p => new CapturePerson(p.Id, p.Name))], b.Labels);
}

/// <summary>"Liste": everything the person sees as one board by day: columns on a computer, one list on a phone that opens at today. Overdue, later and without a day are cut at <see cref="BoardPage.Stretch"/> rows with "more" (<c>?more=</c>).</summary>
// PERF-04: up to 3 x 100 rows, each with its tick's and star's form
[Budget(Kb = 900, Calls = 7, Trips = 8)]
[Page("/", "items.read")]
public sealed class TodayPage(ReadBoard read, ReadDone readDone, ReadItemRow readRow, ReadTidyState readTidy, TodoBadges badges, ReadAiChoice readAi, FamilySize family, LastView last) : BoardPage(read, readDone, readRow, readTidy, badges, readAi, family, last)
{
    private protected override string Path => "/";

    private protected override string TitleKey => "nav.list";

    private protected override OneList Make() => Start();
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
public sealed class InboxPage : Page
{
    public override ValueTask Load(PageContext c) { c.Redirect("/areas?t=none"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}

[Page("/upcoming", "items.read")]
public sealed class UpcomingPage() : OldListPage("", "#later");

[Page("/items", "items.read")]
public sealed class ItemsPage() : OldListPage("");

/// <summary>"Erledigt" was a page of its own: its address leads to the list with that filter.</summary>
[Page("/done", "items.read")]
public sealed class DonePage() : OldListPage("show=done");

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
