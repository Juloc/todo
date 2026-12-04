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

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _me = c.Caller?.UserId ?? Guid.Empty;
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

    public override void Define(PageBody page)
    {
        page.Title("away.title").Sub("away.sub").Layout("narrow stack");
        page.Add(new Card(null, _away.Spans.Length == 0 ? new EmptyState("plane", "away.empty.title", "away.empty.text") : new Rows(_away.Spans, _canWrite)));
        if (!_canWrite) return;
        var choices = new Choice[_people.Length];
        for (var k = 0; k < choices.Length; k++) choices[k] = new Choice(_people[k].Id.ToString("D"), "form.person_name", null, _people[k].Name);
        var today = Days.Text(_away.Today);
        page.Add(new Card("away.new", new Form("/settings/away",
            new FormSelect("who", "away.who", Form, choices, _me.ToString("D")),
            new FormControl("from", "away.from", Form, ControlKind.Date, start: today).Required(),
            new FormControl("to", "away.to", Form, ControlKind.Date, start: today).Required(),
            new Button("away.add", ButtonKind.Primary) { IconName = Ic.Plus })));
    }

    private sealed class Rows(AwayRow[] spans, bool canWrite) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("list lines area-list"u8);
            foreach (var a in spans)
            {
                h.Open(Tag.Li); h.Class("row"u8);
                h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, "plane"); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("g"u8);
                h.Open(Tag.Span); h.Class("rn"u8); h.Text(a.UserName); h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("rm"u8); h.ShortDate(a.From); h.Text(" – "); h.ShortDate(a.To); h.Close(Tag.Span);
                h.Close(Tag.Span);
                if (canWrite) PostButton.Write(ref h, "/settings/away/", a.Id, "/delete", "away.remove", ButtonKind.QuietDanger, Ic.Trash, true);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
        }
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
