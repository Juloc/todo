using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Base.Web.Settings;
using Todo.Components;
using Todo.Logic;
using Todo.Pages;
using Todo.Services;

namespace Todo.Ai;

/// <summary>
/// The pages of the AI (docs/ARCHITECTURE.md, section 13), plain markup of the base's parts; the look follows the new interface rules later. Every page works without script, and none shows an error page when the AI is not there: it says so in a
/// note with the way to the base's AI settings. A proposal is never saved by asking: the page that shows it posts what the person kept or changed, and THAT is what is saved (<c>step=take</c>).
/// </summary>
internal static class AiBits
{
    /// <summary>The note a page shows when the AI is not set up: what is missing, with the key to allow it at JulOS for who may; without any link the way to the base's AI settings.</summary>
    public static IComponent Off(OutsideWay? missing) => missing is { Kind: OutsideWayKind.NeedsHubRight }
        ? new Card(null, new OutsideMissing(missing, AiLink.Name))
        : new Card(null, new Notice("info", new T("tai.off")), new El(Tag.P, new LinkButton("/settings/ai", "tai.off_link", ButtonKind.Tonal) { IconName = Ic.Spark }));

    /// <summary>What stands between this app and the AI while it is not set up; null when it is.</summary>
    public static async ValueTask<OutsideWay?> MissingAsync(PageContext c, ReadAiState state, bool configured) =>
        !configured && await c.Run(state, new None()) is { Ok: true } read ? read.Value.Way : null;

    /// <summary>
    /// What stands where an AI help would, while the AI is set up but not switched on for the person: what this help sends (<paramref name="sends"/>), what else the switch covers, and the key that switches it on (posts
    /// <paramref name="name"/> = <c>on</c> to <paramref name="action"/>, which goes on at once).
    /// </summary>
    public static IComponent TurnOn(string action, string sends, string name = "step") =>
        new Form(action, new El(Tag.P, new T(sends)), new Muted("tai.on.all"),
            new Button("tai.on", ButtonKind.Primary) { Name = name, Value = "on", IconName = Ic.Spark, Wide = true },
            new QuietLink("/settings/ai-todo", "tai.off_link") { IconName = Ic.Settings }) { Layout = "stack" };

    /// <summary>The person's own switch of the base (<c>/settings/ai</c>), set by their press; nothing else of their settings changes.</summary>
    public static async ValueTask<Error?> SwitchOnAsync(PageContext c, SaveSettings save)
    {
        var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Flag(HubAi.EnabledKey, true)]));
        return saved.Ok ? null : saved.Error!;
    }

    public static Choice[] AreaChoices(AiArea[] areas)
    {
        var choices = new Choice[areas.Length + 1];
        choices[0] = new Choice("", "form.no_area");
        for (var k = 0; k < areas.Length; k++) choices[k + 1] = new Choice(areas[k].Id.ToString("D"), "form.area_name", areas[k].Icon, areas[k].Name);
        return choices;
    }

    /// <summary>An item that is not the person's to see is "not found" like on every page; any other fault of a proposal shows in the form again.</summary>
    public static PageResult Failed(Error error) => error.Kind is ErrorKind.NotFound or ErrorKind.Forbidden ? PageResult.From(error) : PageResult.Again(error);

    public static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One sentence, a proposal, and the person's yes: "Bad putzen jeden Samstag, 30 Minuten" becomes an item they can still change before it is saved.</summary>
[Page("/ai/new", "items.write", MaxBody = 8192)]
public sealed class AiItemPage(ReadAiChoice choice, ReadAiState aiState, SaveSettings settings, ProposeItem propose, SaveItem save, ListAreas listAreas) : Page
{
    private static readonly Choice[] Whose = [new("household", "form.household"), new("mine", "form.mine")];
    private static readonly Choice[] Comes = [new("after", "form.comes.after"), new("every", "form.comes.every"), new("weekdays", "form.comes.weekdays"), new("once", "form.comes.once")];
    private static readonly Choice[] Units = [new("day", "form.unit.day"), new("week", "form.unit.week"), new("month", "form.unit.month")];

    private OutsideWay? _missing;
    private bool _available = true, _configured, _posted;
    private ItemSuggestion? _s;
    private string _sent = "";

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(choice, new None());
        (_available, _configured) = (r.Ok && r.Value.Available, r.Ok && r.Value.Configured);
        _missing = await AiBits.MissingAsync(c, aiState, _configured);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _posted = true;
        if (form.Get("step") == "take")
        {
            // what the person kept or changed is what is saved, through the same service as the form of a new item
            var made = await c.Run(save, Take(form));
            if (made.Ok) return PageResult.Redirect("/items/" + made.Value.ToString("D"), "hint.saved");
            // the form shows again with what was posted (a wrong field is named); only the areas to choose from are read again
            var areas = await c.Run(listAreas, new None());
            _s = new ItemSuggestion(new ItemProposal("", null, null, "once", 1, "day", 0, null), areas.Ok ? [.. areas.Value.Select(a => new AiArea(a.Id, a.Name, a.Icon, a.Household))] : []);
            return PageResult.Again(made.Error!);
        }
        if (form.Get("step") == "on")
        {
            if (await AiBits.SwitchOnAsync(c, settings) is { } error) return PageResult.From(error);
            return PageResult.Render();                       // the sentence comes next
        }
        // the window of a new task sends its title here
        var result = await c.Run(propose, new SentenceInput(_sent = form.Get("text") is { Length: > 0 } text ? text : form.Get("title")));
        if (!result.Ok) return AiBits.Failed(result.Error!);
        _s = result.Value;
        return PageResult.Render();
    }

    /// <summary>The proposal as the person kept or changed it.</summary>
    private static ItemInput Take(FormData form)
    {
        static int? Int(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        var comes = form.Get("comes") is "after" or "every" or "weekdays" ? form.Get("comes") : "once";
        var days = 0;
        for (var d = 0; d < 7; d++) if (form.Get("d" + (d + 1)) == "1") days |= 1 << d;
        return new ItemInput(null, 0, form.Get("title"), "", form.Get("whose") != "mine", Guid.TryParse(form.Get("area"), out var area) ? area : null,
            comes, comes == "once" ? null : Int(form.Get("n")), comes == "once" ? null : form.Get("unit"), comes == "weekdays" ? days : 0, null, comes == "once" ? Days.Parse(form.Get("due")) : null, Int(form.Get("minutes")));
    }

    public override void Define(PageBody page)
    {
        page.Title("tai.title").Sub("tai.sub").Back("/").Layout("narrow stack");
        if (!_available && !_posted) { page.Add(_configured ? new Card(null, AiBits.TurnOn("/ai/new", "tai.on.item")) : AiBits.Off(_missing)); return; }
        if (_s is null)
        {
            page.Add(new Card("tai.card", new Form("/ai/new",
                new FormControl("text", "tai.sentence", Form, maxLength: 400, start: _sent).Required().Autofocus().Hints("off").Placeholder("tai.sentence_hint"),
                new HiddenField("step", "ask"),
                new Button("tai.propose", ButtonKind.Primary) { IconName = Ic.Spark }) { Id = TaskForm.FormId }));      // the new task's window sends here too: with its name the message of a failure comes back
            return;
        }
        var p = _s.Proposal;
        var areas = _s.Areas;
        var weekdays = new IComponent[7];
        for (var d = 0; d < 7; d++) weekdays[d] = new FormCheck("d" + (d + 1), Bits.WeekdayKeys[d], Form, (p.Days & (1 << d)) != 0);
        // household unless the AI proposed a private area
        var household = !(p.AreaId is { } id && Array.Find(areas, a => a.Id == id)?.Household == false);
        page.Add(new Notice("info", new T("tai.proposal_hint")));
        page.Add(new Card("tai.proposal", new Form("/ai/new",
            new FormControl("title", "form.title", Form, maxLength: 200, start: p.Title).Required().Hints("off"),
            new FormSegmented("whose", "form.whose", Form, Whose, household ? "household" : "mine"),
            new FormSelect("area", "form.area", Form, AiBits.AreaChoices(areas), p.AreaId?.ToString("D") ?? ""),
            new FormSegmented("comes", "form.comes", Form, Comes, p.Comes),
            new ShownWhen(Form, "comes", ["once"], new El(Tag.Div,
                new FormControl("n", "form.n", Form, ControlKind.Number, start: AiBits.Num(p.N)).Range("1", "365"),
                new ShownWhen(Form, "comes", ["weekdays"], new FormSelect("unit", "form.unit", Form, Units, p.Unit)) { Not = true }).Class("form-row")) { Not = true },
            new ShownWhen(Form, "comes", ["weekdays"], new El(Tag.Div, [new El(Tag.P, new T("form.weekdays")).Class("field-label"), new El(Tag.Div, weekdays).Class("weekday-checks")]).Class("field")),
            new ShownWhen(Form, "comes", ["once"], new FormControl("due", "form.due", Form, ControlKind.Date, start: p.DueOn is { } due ? Days.Text(due) : "")),
            new FormControl("minutes", "form.minutes", Form, ControlKind.Number, start: p.Minutes is { } m ? AiBits.Num(m) : "").Range("1", "600"),
            new HiddenField("step", "take"),
            new El(Tag.Div, new LinkButton("/", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tai.take", ButtonKind.Primary) { IconName = Ic.Check }).Class("cluster")) { Id = "ai-item-form", Layout = "stack" }));
    }
}

/// <summary>
/// Steps for an item (a task or a project): "Propose steps" asks the AI once; the proposal is a list of steps with a size each, every one with a tick to keep it and its fields to change. "Take over" saves what is ticked, as it stands in the fields,
/// as the steps of the item (a task becomes a project). Nothing else is saved.
/// </summary>
[Page("/items/{id:guid}/steps-ai", "items.write", MaxBody = 16384)]
public sealed class AiStepsPage(ReadAiChoice choice, ReadAiState aiState, SaveSettings settings, ReadItem read, ProposeSteps propose, TakeOverSteps take) : Page
{
    private OutsideWay? _missing;
    private bool _available = true, _configured, _posted;
    private string _title = "";
    private Guid _item;
    private string? _tidy;                               // opened from "Aufräumen": the way back there
    private StepProposal[]? _steps;
    private int[]? _rowNumbers;                          // after a failed take: the number each row had when it was posted (the controls keep their names, so the posted values stay in their rows)

    public override async ValueTask Load(PageContext c)
    {
        _item = c.RouteGuid("id") ?? Guid.Empty;
        _tidy = TidyFrom(c);
        var r = await c.Run(choice, new None());
        (_available, _configured) = (r.Ok && r.Value.Available, r.Ok && r.Value.Configured);
        _missing = await AiBits.MissingAsync(c, aiState, _configured);
        var item = await c.Run(read, _item);
        if (!item.Ok) { c.Fail(item.Error!); return; }
        _title = item.Value.Item.Title;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _posted = true;
        _item = c.RouteGuid("id") ?? Guid.Empty;
        _tidy = TidyFrom(c);
        if (form.Get("step") == "take")
        {
            var kept = new List<StepProposal>();
            var keptRows = new List<int>();
            for (var k = 1; k <= AiAnswers.MaxSteps; k++)
                if (form.Get("k" + k) is "1" or "on" or "true")
                {
                    kept.Add(new StepProposal(form.Get("t" + k), int.TryParse(form.Get("m" + k), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : null));
                    keptRows.Add(k);
                }
            var made = await c.Run(take, new TakeStepsInput(_item, [.. kept]));
            if (made.Ok) return PageResult.Redirect(_tidy ?? "/items/" + _item.ToString("D"), "hint.steps_taken");
            _title = form.Get("title");
            _rowNumbers = [.. Enumerable.Range(1, AiAnswers.MaxSteps).Where(k => form.Get("t" + k).Length > 0 || form.Get("k" + k).Length > 0)];
            _steps = [.. _rowNumbers.Select(_ => new StepProposal("", null))];
            return PageResult.Again(OnRows(made.Error!, keptRows));
        }
        if (form.Get("step") == "on" && await AiBits.SwitchOnAsync(c, settings) is { } error) return PageResult.From(error);
        var result = await c.Run(propose, _item);
        if (!result.Ok) return AiBits.Failed(result.Error!);
        (_title, _steps) = (result.Value.Title, result.Value.Steps);
        return PageResult.Render();
    }

    /// <summary>The service names a wrong field by the position among the kept steps (<c>title2</c>); the page's controls are named by the row's own number, so the name is mapped to the control that holds the value.</summary>
    private static Error OnRows(Error error, List<int> keptRows)
    {
        if (error.Fields is null) return error;
        var fields = new Dictionary<string, string>();
        foreach (var (name, why) in error.Fields)
        {
            var stem = name.StartsWith("title", StringComparison.Ordinal) ? "t" : name.StartsWith("minutes", StringComparison.Ordinal) ? "m" : null;
            var at = stem is null ? 0 : int.TryParse(name.AsSpan(stem == "t" ? 5 : 7), NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : 0;
            fields[at >= 1 && at <= keptRows.Count ? stem + AiBits.Num(keptRows[at - 1]) : name] = why;
        }
        return error with { Fields = fields };
    }

    private static string? TidyFrom(PageContext c) => Back.Path(c.Query("from"), "") is var from && from.StartsWith("/tidy?", StringComparison.Ordinal) ? from : null;

    public override void Define(PageBody page)
    {
        var own = "/items/" + _item.ToString("D");
        var back = _tidy ?? own;
        var action = own + "/steps-ai" + (_tidy is null ? "" : "?from=" + Uri.EscapeDataString(_tidy));
        page.Title("tai.steps.title").Sub("tai.steps.sub").Back(back).Layout("narrow stack");
        page.Add(new El(Tag.P, new Say("tai.steps.for", ("title", _title))).Class("muted"));
        if (!_available && !_posted) { page.Add(_configured ? new Card(null, AiBits.TurnOn(action, "tai.on.steps")) : AiBits.Off(_missing)); return; }
        if (_steps is null)
        {
            page.Add(new Card(null, new Form(action, new HiddenField("step", "ask"), new Button("tai.steps.ask", ButtonKind.Primary) { IconName = Ic.Spark })));
            return;
        }
        var rows = new List<IComponent>();
        for (var k = 0; k < _steps.Length; k++)
        {
            var n = AiBits.Num(_rowNumbers?[k] ?? k + 1);
            rows.Add(new El(Tag.Div,
                new FormCheck("k" + n, "tai.steps.keep", Form, true),
                new FormControl("t" + n, "tai.steps.step", Form, maxLength: 200, start: _steps[k].Title).Hints("off"),
                new FormControl("m" + n, "tai.steps.minutes", Form, ControlKind.Number, start: _steps[k].Minutes is { } m ? AiBits.Num(m) : "").Range("1", "600")).Class("stack").Class("s"));
        }
        rows.Add(new HiddenField("step", "take"));
        rows.Add(new HiddenField("title", _title));
        rows.Add(new El(Tag.Div, new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tai.steps.take", ButtonKind.Primary) { IconName = Ic.Check }).Class("cluster"));
        page.Add(new Notice("info", new T("tai.proposal_hint")));
        page.Add(new Card("tai.steps.proposal", new Form(action, [.. rows])));
    }
}

/// <summary>
/// An area and a size for an item that has none. After a new item is saved without both (and the person's switch is on) the form leads here with <c>?auto=1</c> and the proposal is asked at once; from the item's page "Propose area and size" leads
/// here without it and asks only on the button. The automatic ask is made once per person and item (<see cref="NoteAutoFill"/>). "Take over" saves the two fields as they stand and only where the item still has none.
/// </summary>
[Page("/items/{id:guid}/fill-ai", "items.write", MaxBody = 4096)]
public sealed class AiFillPage(ReadAiChoice choice, ReadAiState aiState, SaveSettings settings, NoteAutoFill noteAsked, ProposeFill propose, ApplyFill apply, ListAreas listAreas) : Page
{
    private OutsideWay? _missing;
    private bool _available = true, _configured, _posted;
    private Guid _item;
    private FillSuggestion? _s;
    private Error? _error;

    public override async ValueTask Load(PageContext c)
    {
        _item = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(choice, new None());
        (_available, _configured) = (r.Ok && r.Value.Available, r.Ok && r.Value.Configured);
        _missing = await AiBits.MissingAsync(c, aiState, _configured);
        if (!_available || c.Query("auto") != "1") return;
        if (!r.Value.Suggest) return;                     // the person's switch "Propose area and size" is off: nothing is asked on load (the button still asks)
        var first = await c.Run(noteAsked, _item);                // remembered per person and item: a reload or a typed address never asks again
        if (!first.Ok) { if (first.Error!.Kind == ErrorKind.NotFound) c.Fail(first.Error!); else _error = first.Error; return; }
        if (!first.Value) return;
        var result = await c.Run(propose, _item);
        if (result.Ok) _s = result.Value;
        else if (result.Error!.Kind == ErrorKind.NotFound) c.Fail(result.Error!);
        else _error = result.Error;                       // the proposal did not come: the page says why and leaves the item as it is
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _posted = true;
        _item = c.RouteGuid("id") ?? Guid.Empty;
        if (form.Get("step") == "take")
        {
            var minutes = int.TryParse(form.Get("minutes"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : (int?)null;
            var made = await c.Run(apply, new ApplyFillInput(_item, Guid.TryParse(form.Get("area"), out var a) ? a : null, minutes));
            if (made.Ok) return PageResult.Redirect("/items/" + _item.ToString("D"), "hint.saved");
            if (made.Error!.Fields is null) return PageResult.From(made.Error!);
            // a wrong field: the two fields show again with what was posted (the fields that were there are named by the hidden values; the areas are read again, no call to the AI)
            var areas = await c.Run(listAreas, new None());
            var household = form.Get("household") == "1";
            _s = new FillSuggestion(_item, "", null, null, form.Get("needs_area") == "1", form.Get("needs_minutes") == "1",
                areas.Ok ? [.. areas.Value.Where(a => a.Household || !household).Select(a => new AiArea(a.Id, a.Name, a.Icon, a.Household))] : []);
            return PageResult.Again(made.Error!);
        }
        if (form.Get("step") == "on" && await AiBits.SwitchOnAsync(c, settings) is { } error) return PageResult.From(error);
        var result = await c.Run(propose, _item);
        if (!result.Ok) return AiBits.Failed(result.Error!);
        _s = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var back = "/items/" + _item.ToString("D");
        page.Title("tai.fill.title").Sub("tai.fill.sub").Back(back).Layout("narrow stack");
        if (!_available && !_posted) { page.Add(_configured ? new Card(null, AiBits.TurnOn(back + "/fill-ai", "tai.on.fill")) : AiBits.Off(_missing)); return; }
        if (_error is not null) page.Add(new Notice("warn", new T("err." + _error.Code)));
        if (_s is null)
        {
            page.Add(new Card(null, new Form(back + "/fill-ai", new HiddenField("step", "ask"), new Button("tai.fill.ask", ButtonKind.Primary) { IconName = Ic.Spark })));
            return;
        }
        var fields = new List<IComponent>();
        if (_s.NeedsArea) fields.Add(new FormSelect("area", "form.area", Form, AiBits.AreaChoices(_s.Areas), _s.AreaId?.ToString("D") ?? ""));
        if (_s.NeedsMinutes) fields.Add(new FormControl("minutes", "form.minutes", Form, ControlKind.Number, start: _s.Minutes is { } m ? AiBits.Num(m) : "").Range("1", "600"));
        fields.Add(new HiddenField("step", "take"));
        fields.Add(new HiddenField("needs_area", _s.NeedsArea ? "1" : "0"));
        fields.Add(new HiddenField("needs_minutes", _s.NeedsMinutes ? "1" : "0"));
        fields.Add(new HiddenField("household", _s.Areas.Length > 0 && _s.Areas.All(a => a.Household) ? "1" : "0"));          // only to name the same areas again after a wrong field
        fields.Add(new El(Tag.Div, new LinkButton(back, "tai.fill.skip", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tai.take", ButtonKind.Primary) { IconName = Ic.Check }).Class("cluster"));
        page.Add(new Notice("info", new T("tai.proposal_hint")));
        page.Add(new Card("tai.fill.proposal", new Form(back + "/fill-ai", [.. fields])));
    }
}

/// <summary>Settings, AI in todo: the switch of the person (the proposal for a new item). Whether the AI works at all, and the daily limit, are the base's card and the hub's.</summary>
[Page("/settings/ai-todo", "items.read", MaxBody = 4096)]
public sealed class AiSettingsPage(ReadAiChoice read, ReadAiState aiState, SaveAiChoice save, BaseAppOptions options) : Page
{
    private OutsideWay? _missing;
    private AiChoice _choice = new(false, true, false);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choice = r.Value;
        _missing = await AiBits.MissingAsync(c, aiState, _choice.Configured);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new AiChoiceInput(form.Get("suggest") == "1"));
        return result.Ok ? PageResult.Redirect("/settings/ai-todo", "hint.ai_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("aiset.title").Sub("aiset.sub").Layout("narrow stack");
        page.Add(AiTabs.Bar(options, "/settings/ai-todo"));
        // not usable yet: what is missing and the key for it, never only the sentence
        if (_missing is { Kind: OutsideWayKind.NeedsHubRight }) page.Add(new Card(null, new OutsideMissing(_missing, AiLink.Name)));
        else if (!_choice.Available) page.Add(new Notice("warn", new T("aiset.off"), GBits.Cluster(new LinkButton(AiCard.Address, "aiset.to_switch", ButtonKind.Tonal) { IconName = Ic.Spark })));
        page.Add(new Card("aiset.card", new Form("/settings/ai-todo",
            Tip.Beside(new FormSwitch("suggest", "aiset.suggest", Form, _choice.Suggest), "suggest-tip", "aiset.suggest_hint")) { Id = "aiset-form", Autosave = true }));
    }
}
