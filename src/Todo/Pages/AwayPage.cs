using Base.Core;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Who is away (docs/ARCHITECTURE.md, section 3): the spans that have not ended, and a dialog (<see cref="AwayNewPage"/>) that marks a person away from a day to a day. Any adult may mark any adult away and take a span
/// back (one household, trust between adults); a chore that takes turns skips the person on those days. Two service calls.
/// </summary>
// PERF-04: three reads (the spans, the people, the rotating chores), one trip each, and the page chrome's own: four trips
[Budget(Trips = 4)]
[Page("/settings/away", "items.read")]
public sealed class AwayPage(ListAway list, ListFamily family, ReadRotations rotations) : Page
{
    private AwayList _away = new([], default);
    private FamilyRow[] _people = [];
    private RotationList _rota = new([], default);
    private bool _canWrite;
    private string? _sortKey, _sortDir;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _sortKey = c.Query("sort"); _sortDir = c.Query("dir");
        var a = await c.Run(list, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _away = a.Value;
        var p = await c.Run(family, new Base.Service.None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
        var r = await c.Run(rotations, new Base.Service.None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _rota = r.Value;
    }

    // the columns that sort (UI-17); the state is a word, not a colour (UI-18): running today, still to come
    private static readonly string[] Sorts = ["who", "from", "to"];

    private static Column<AwayRow>[] Columns(DateOnly today) =>
    [
        new("away.col.who", static (ref Html h, AwayRow a) => h.Text(a.UserName)) { SortKey = "who", Width = ColumnWidth.Medium },
        new("away.col.from", static (ref Html h, AwayRow a) => h.ShortDate(a.From)) { SortKey = "from", Width = ColumnWidth.Narrow },
        new("away.col.to", static (ref Html h, AwayRow a) => h.ShortDate(a.To)) { SortKey = "to", Width = ColumnWidth.Narrow },
        // on a phone the two days share a line and the state has its own, so no date is cut
        new("away.col.state", (ref Html h, AwayRow a) => { if (a.From <= today) StateTag.Write(ref h, "waiting", "away.state.now"); else StateTag.Write(ref h, "hidden", "away.state.ahead", icon: Ic.Calendar); }) { OwnLine = true, Width = ColumnWidth.Narrow },
    ];

    // the name takes a fixed width, so the others share the rest and the state stays in sight beside the long span
    private Column<FamilyRow>[] FamilyColumns()
    {
        var total = Math.Max(1, _people.Sum(x => x.DoneThisMonth));
        var spans = _away.Spans;
        var today = _away.Today;
        return
        [
            new("family.col.name", static (ref Html h, FamilyRow r) => { h.Open(Tag.Span); h.Class("line"u8); new Avatar(r.Name).Write(ref h); h.Open(Tag.Span); h.Text(r.Name); h.Close(Tag.Span); h.Close(Tag.Span); }) { Width = ColumnWidth.Medium },
            new("family.col.role", static (ref Html h, FamilyRow r) => h.T(r.Admin ? "family.role.admin" : "family.role.member")) { PhoneHide = true, From = ColumnFrom.L, Width = ColumnWidth.Narrow },
            new("family.col.done", static (ref Html h, FamilyRow r) => h.Text(r.DoneThisMonth.ToString(System.Globalization.CultureInfo.InvariantCulture))) { PhoneHide = true, Width = ColumnWidth.Narrow },      // a bare number says nothing without its head
            new("family.col.share", (ref Html h, FamilyRow r) =>
            {
                h.Open(Tag.Span); h.Class("share-cell"u8);
                new Meter(r.DoneThisMonth, total) { Bare = true, LabelKey = "family.col.share", Text = "" }.Write(ref h);
                h.Open(Tag.Span); h.Class("muted small"u8); h.Text((100 * r.DoneThisMonth / total).ToString(System.Globalization.CultureInfo.InvariantCulture) + " %"); h.Close(Tag.Span);
                h.Close(Tag.Span);
            }) { PhoneHide = true, From = ColumnFrom.L },
            new("family.col.away", (ref Html h, FamilyRow r) =>
            {
                var span = spans.Where(x => x.UserId == r.Id).OrderBy(x => x.From).FirstOrDefault();
                if (span is null) { h.Text("–"); return; }
                h.ShortDate(span.From); h.Text(" – "); h.ShortDate(span.To);
            }) { PhoneHide = true, Wrap = true },          // takes the room that is left: a span over the turn of the year is long
            new("family.col.state", (ref Html h, FamilyRow r) =>
            {
                if (spans.Any(x => x.UserId == r.Id && x.From <= today)) StateTag.Write(ref h, "waiting", "family.state.away"); else StateTag.Write(ref h, "ok", "family.state.active");
            }) { Width = ColumnWidth.Narrow },
        ];
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.away").Sub("family.sub").Layout("stack");
        page.Add(new Table<FamilyRow>(_people, FamilyColumns(), "family.title") { LabelKey = "family.card", Explorer = true, Key = "family" });
        var sort = TableSort.Parse(_sortKey, _sortDir, Sorts, "from", false);
        var rows = (AwayRow[])_away.Spans.Clone();
        Array.Sort(rows, (x, y) =>
        {
            var d = sort.Key switch { "who" => string.Compare(x.UserName, y.UserName, StringComparison.CurrentCultureIgnoreCase), "to" => x.To.CompareTo(y.To), _ => x.From.CompareTo(y.From) };
            return sort.Descending ? -d : d;
        });
        page.Add(new Table<AwayRow>(rows, Columns(_away.Today), "away.empty.title")
        {
            LabelKey = "away.title",
            Explorer = true,
            Key = "away",
            Empty = new EmptyState("plane", "away.empty.title", "away.empty.text"),
            Sort = new TableSort(sort.Key, sort.Descending, "/settings/away"),
            Actions = _canWrite ? static (ref Html h, AwayRow a) => RowAction.Post(ref h, "/settings/away/", a.Id, "/delete", "away.remove", Ic.Trash, RowKind.Danger, "do", "1", "/settings/away") : null,
            RowMenu = _canWrite ? new TableMenu<AwayRow>(static a => a.Id, MenuItem.Post("away.remove", "/settings/away/" + TableMenu<AwayRow>.IdMark + "/delete", Ic.Trash, true, ("next", TableMenu<AwayRow>.HereMark))) { PhoneOnly = true } : null,
        });
        if (_rota.Rows.Length > 0)
        {
            var lines = new IComponent[_rota.Rows.Length];
            for (var k = 0; k < lines.Length; k++)
                lines[k] = new ListRow(new Avatar(_rota.Rows[k].Next), new Text(_rota.Rows[k].Title), new Components.RotationLine(_rota.Rows[k], _rota.Today)) { Href = "/items/" + _rota.Rows[k].ItemId.ToString("D") + "/window?from=%2Fsettings%2Faway" };
            page.Add(new Card("rota.title", new RowList(lines)));
        }
        // the form to add is a dialog of its own, opened by the page's main action
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/settings/away/new", "away.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>Marking a person away, as a dialog over the list (decision 483).</summary>
[Page("/settings/away/new", "items.write", MaxBody = 4096)]
public sealed class AwayNewPage(ListAway list, ListFamily family, SaveAway save) : Page
{
    private FamilyRow[] _people = [];
    private DateOnly _today;
    private Guid _me;

    public override async ValueTask Load(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        var a = await c.Run(list, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _today = a.Value.Today;
        var p = await c.Run(family, new Base.Service.None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var fields = new Dictionary<string, string>();
        var from = Days.Parse(form.Get("from"));
        var to = Days.Parse(form.Get("to"));
        if (from is null) fields["from"] = Validator.Required;
        if (to is null) fields["to"] = Validator.Required;
        if (!Guid.TryParse(form.Get("user"), out var who)) fields["user"] = Validator.Required;       // "user" is the service's field too (SaveAway), so its errors land on this control
        if (fields.Count > 0) return PageResult.From(new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", fields));
        var result = await c.Run(save, new AwayInput(who, from!.Value, to!.Value));
        return result.Ok ? PageResult.Redirect("/settings/away", "hint.away_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "away-form";
        var choices = new Choice[_people.Length];
        for (var k = 0; k < choices.Length; k++) choices[k] = new Choice(_people[k].Id.ToString("D"), "form.person_name", null, _people[k].Name);
        var today = Days.Text(_today);
        page.Title("away.new").AddDialog(new DialogCard("away.new", "/settings/away",
            [new Form("/settings/away/new",
                new FormSelect("user", "away.who", Form, choices, _me.ToString("D")),
                new FormControl("from", "away.from", Form, ControlKind.Date, start: today).Required(),
                new FormControl("to", "away.to", Form, ControlKind.Date, start: today).Required()) { Id = id }],
            [], [new LinkButton("/settings/away", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 's'));
    }
}

/// <summary>Takes an away span back (a post of the away page).</summary>
[Page("/settings/away/{id:guid}/delete", "items.write", PostOnly = true, MaxBody = 4096)]
public sealed class AwayDeletePage(DeleteAway delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/settings/away", "hint.away_removed") : PageResult.From(result.Error!);
    }
}
