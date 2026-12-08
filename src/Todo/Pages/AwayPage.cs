using Base.Core;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Who is away (docs/ARCHITECTURE.md, section 3): the spans that have not ended, and a short form that marks a person away from a day to a day. Any adult may mark any adult away and take a span
/// back (one household, trust between adults); a chore that takes turns skips the person on those days. Two service calls.
/// </summary>
[Page("/settings/away", "items.read")]
public sealed class AwayPage(ListAway list, ListPeople people, SaveAway save) : Page
{
    private AwayList _away = new([], default);
    private PersonRow[] _people = [];
    private bool _canWrite;
    private Guid _me;
    private string? _sortKey, _sortDir;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _me = c.Caller?.UserId ?? Guid.Empty;
        _sortKey = c.Query("sort"); _sortDir = c.Query("dir");
        var a = await c.Run(list, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _away = a.Value;
        var p = await c.Run(people, new Base.Service.None());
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
        if (!Guid.TryParse(form.Get("who"), out var who)) fields["who"] = Validator.Required;
        if (fields.Count > 0) return PageResult.From(new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", fields));
        var result = await c.Run(save, new AwayInput(who, from!.Value, to!.Value));
        return result.Ok ? PageResult.Redirect("/settings/away", "hint.away_saved") : PageResult.From(result.Error!);
    }

    // the columns that sort (UI-17); the state is a word, not a colour (UI-18): running today, still to come
    private static readonly string[] Sorts = ["who", "from", "to"];

    private static Column<AwayRow>[] Columns(DateOnly today) =>
    [
        new("away.col.who", static (ref Html h, AwayRow a) => h.Text(a.UserName)) { SortKey = "who" },
        new("away.col.from", static (ref Html h, AwayRow a) => h.Text(Days.Text(a.From))) { SortKey = "from" },
        new("away.col.to", static (ref Html h, AwayRow a) => h.Text(Days.Text(a.To))) { SortKey = "to" },
        new("away.col.state", (ref Html h, AwayRow a) => { if (a.From <= today) StateTag.Write(ref h, "ok", "away.state.now"); else StateTag.Write(ref h, "waiting", "away.state.ahead"); }),
    ];

    public override void Define(PageBody page)
    {
        page.Title("away.title").Sub("away.sub").Layout("narrow stack");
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
            Foot = new Say("table.shown", ("n", rows.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            Actions = _canWrite ? static (ref Html h, AwayRow a) => RowAction.Post(ref h, "/settings/away/", a.Id, "/delete", "areas.remove_row", Ic.Trash, RowKind.Main, "do", "1", "/settings/away") : null,
        });
        if (!_canWrite) return;
        var choices = new Choice[_people.Length];
        for (var k = 0; k < choices.Length; k++) choices[k] = new Choice(_people[k].Id.ToString("D"), "form.person_name", null, _people[k].Name);
        var today = Days.Text(_away.Today);
        page.Add(new Card("away.new", new Form("/settings/away",
            new FormSelect("who", "away.who", Form, choices, _me.ToString("D")),
            new FormControl("from", "away.from", Form, ControlKind.Date, start: today).Required(),
            new FormControl("to", "away.to", Form, ControlKind.Date, start: today).Required()) { Id = "away-form" }));
        // one save per area, in the pill (UI-26)
        page.Add(new ActionBar(null, null, new Button("away.add", ButtonKind.Primary) { FormId = "away-form", IconName = Ic.Plus }) { Pill = true });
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
