using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// The two addresses of the one window of a task (<see cref="TaskForm"/>): <c>/items/new</c> makes one, <c>/items/{id}/window</c> changes it. Both post the same fields, read once and saved by <see cref="SaveTask"/>.
/// </summary>
internal static class TaskPosts
{
    /// <summary>The way a repeat was set last, per person: "line" or "say".</summary>
    internal const string WayKey = "rhythm_way";
    internal static readonly string[] Ways = ["line", "say"];

    internal static async ValueTask<bool> WroteAsync(PageContext c, ReadPersonSettings settings) =>
        await c.Run(settings, new None()) is { Ok: true } stored && stored.Value.TryGetValue(WayKey, out var json) && json.Trim('"') == "say";

    internal static async ValueTask KeepWayAsync(PageContext c, SaveSettings save, TaskInput input)
    {
        if (input.Repeat == "own" || input.Say.Length > 0) await c.Run(save, new SaveSettingsInput([SettingChange.Text(WayKey, input.Wrote || input.Say.Length > 0 ? "say" : "line")]));
    }

    /// <summary>A new area or label needs the right to make one.</summary>
    public static Error? MayName(PageContext c, TaskInput t) =>
        (t.NewArea.Length > 0 || t.NewLabel.Length > 0) && !c.Allows("areas.write") ? Error.Forbidden("forbidden", "You may not make areas or labels.") : null;

    /// <summary>The row an old address asked for (<c>?pick=</c>), as the window names it.</summary>
    public static string Open(string? pick) => pick switch { "day" or "date" => "due", "time" or "clock" => "time", "repeat" => "repeat", "area" => "area", "person" => "who", "label" => "labels", "all" => "more", _ => "" };
}

/// <summary>
/// A new task. <c>?kind=</c>, <c>?day=</c>, <c>?who=</c> and <c>?area=</c> say how the window starts; <c>?from=</c> the list it stands over. Several lines in the title are one task each: the preview of <see cref="CapturePage"/> shows them first.
/// </summary>
// PERF-04: people, areas, labels and the AI's switch
[Budget(Calls = 4, Trips = 5)]
[Page("/items/new", "items.write", MaxBody = 32768)]
public sealed class TaskNewPage(ListPeople people, ListAreas areas, ListLabels labels, ReadAiChoice aiChoice, ReadPersonSettings settings, SaveSettings saveSettings, SaveTask save, CapturePreviewLines preview, TextCatalog texts, Zones zones, TimeProvider time) : Page
{
    private PersonRow[] _people = [];
    private AreaRow[] _areas = [];
    private LabelRow[] _labels = [];
    private TextSet _texts = default!;
    private AiChoice? _ai;
    private string _from = "/";
    private CaptureLinesInput? _lines;
    private CapturePreview? _rows;
    private Guid _me;
    private DateOnly _today;
    private bool _mayAreas;
    private string _kind = "task", _who = ForWhom.MineValue;
    private Guid? _area;
    private DateOnly? _day;

    private bool _sayFirst;

    public override async ValueTask Load(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        _today = Days.Today(zones, c.Caller!, time);
        _mayAreas = c.Allows("areas.write");
        _from = Back.Path(c.Query("from"), "/");
        _texts = texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage);
        var p = await c.Run(people, new None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
        var a = await c.Run(areas, new None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var lb = await c.Run(labels, new None());
        if (!lb.Ok) { c.Fail(lb.Error!); return; }
        _labels = lb.Value;
        _ai = (await c.Run(aiChoice, new None())) is { Ok: true } ai ? ai.Value : null;
        _sayFirst = await TaskPosts.WroteAsync(c, settings);
        if (c.Query("kind") is "list" or "project") _kind = c.Query("kind")!;
        _day = Days.Parse(c.Query("day"));
        // ?who= and ?area=: what the address asks for, only when this person is offered it
        if (c.Query("who") is { } w && (w == ForWhom.HouseholdValue || _people.Any(x => x.Id.ToString("D") == w))) _who = w;
        _area = Guid.TryParse(c.Query("area"), out var g) && _areas.Any(x => x.Id == g) ? g : null;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var input = TaskForm.Read(form, null);
        if (TaskPosts.MayName(c, input) is { } no) return PageResult.From(no);
        if (CaptureLinesInput.Split(input.Title).Length > 1)
        {
            var who = ForWhom.Parse(input.Who, chore: false);
            _from = Back.Path(c.Query("from"), "/");
            _lines = new CaptureLinesInput(input.Title, input.AreaId, who?.Assignee, input.Due, who is { Household: true, Assignee: null });
            var shown = await c.Run(preview, _lines);
            if (!shown.Ok) return PageResult.From(shown.Error!);
            _rows = shown.Value;
            return PageResult.Render();
        }
        var made = await c.Run(save, input);
        if (!made.Ok) return PageResult.From(made.Error!);
        await TaskPosts.KeepWayAsync(c, saveSettings, input);
        var to = Back.Path(c.Query("from"), "/");
        return PageResult.Redirect(to + (to.Contains('?') ? "&" : "?") + "added=" + made.Value.ToString("D"));
    }

    public override void Define(PageBody page)
    {
        if (_lines is not null) { CapturePage.Preview(page, Form, _lines, _rows, _from, failed: false); return; }
        var model = new TaskModel(null, _people, _areas, _labels, _texts, _me, _today, _from, true, _mayAreas)
        {
            Kind = _kind, Who = _who, Area = _area, Day = _day, Ai = _ai is { Available: true }, AiOff = _ai is { Configured: true, Available: false }, SayFirst = _sayFirst,
        };
        page.Title("board.new").Place(_from.Split('?', '#')[0]).AddDialog(TaskForm.Dialog(model, Form, "board.new"));
    }
}

/// <summary>A task that exists, over its list (<c>?from=</c>, opened by the row): the same window with what it holds. A post saves it; a key of a step (<c>act</c>) saves first and then does its one thing.</summary>
// PERF-04: the item, the people, the areas, the labels and the AI's switch
[Budget(Calls = 5, Trips = 6)]
[Page("/items/{id:guid}/window", "items.read", MaxBody = 32768)]
public sealed class TaskPage(ReadItem read, ListPeople people, ListAreas areas, ListLabels labels, ReadAiChoice aiChoice, ReadPersonSettings settings, SaveSettings saveSettings, SaveTask save, Todo.Google.MarkSeries series, TickLine tick, DeleteLine delete, Complete complete, RemoveCompletion remove, MoveStep move,
    TextCatalog texts) : Page
{
    private ItemView _v = default!;
    private PersonRow[] _people = [];
    private AreaRow[] _areas = [];
    private LabelRow[] _labels = [];
    private TextSet _texts = default!;
    private AiChoice? _ai;
    private Guid _me;
    private bool _canWrite, _mayAreas;
    private string _from = "/", _open = "";

    private bool _sayFirst;

    public override async ValueTask Load(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        _canWrite = c.Allows("items.write");
        _mayAreas = c.Allows("areas.write");
        _from = Back.Path(c.Query("from"), "/");
        _open = TaskPosts.Open(c.Query("pick"));
        _texts = texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage);
        var item = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!item.Ok) { c.Fail(item.Error!); return; }
        _v = item.Value;
        var p = await c.Run(people, new None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
        var a = await c.Run(areas, new None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        // a household item takes a household area only
        _areas = [.. a.Value.Where(x => x.Household || !_v.Item.Household)];
        var lb = await c.Run(labels, new None());
        if (!lb.Ok) { c.Fail(lb.Error!); return; }
        _labels = lb.Value;
        // a failure to ask the AI is no failure of the window
        if (_canWrite && _v.Item.State == "open" && _v.Parent is null) _ai = (await c.Run(aiChoice, new None())) is { Ok: true } ai ? ai.Value : null;
        if (_canWrite) _sayFirst = await TaskPosts.WroteAsync(c, settings);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("items.write")) return PageResult.From(Error.Forbidden("forbidden", "You may not change this."));
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var input = TaskForm.Read(form, id);
        if (TaskPosts.MayName(c, input) is { } no) return PageResult.From(no);
        var saved = await c.Run(save, input);
        if (saved.Ok) await TaskPosts.KeepWayAsync(c, saveSettings, input);
        // changed on another device meanwhile: the window again, with what was typed and a notice (saving once more writes it)
        if (!saved.Ok) return saved.Error!.Kind == ErrorKind.Conflict ? PageResult.Again(saved.Error) : PageResult.From(saved.Error!);
        // a repeat set by hand on a task that came from Google is the same series Google brings again
        var google = input.Repeat == "own" && await c.Run(series, id) is { Ok: true, Value: true };
        if (form.Get("act") is not { Length: > 0 } act) return PageResult.Redirect(Back.To(c.Query("from"), id), google ? "hint.google_series" : "hint.saved");

        // a key of a step: the window is saved, now the step's one thing
        await Load(c);
        if (_v is null) return PageResult.From(Error.NotFound());
        var (verb, rest) = act.Split(':', 2) is { Length: 2 } parts ? (parts[0], parts[1]) : (act, "");
        if (!Guid.TryParse(rest, out var line) || _v.Lines.FirstOrDefault(x => x.Id == line) is not { } found) return PageResult.From(Error.NotFound());
        var error = verb switch
        {
            "tick" or "untick" => (await c.Run(tick, new TickLineInput(line, verb == "tick"))).Error,
            "step" => (await c.Run(complete, new CompleteInput(line, Guid.CreateVersion7(), null))).Error,
            "unstep" => found.CompletionId is { } done ? (await c.Run(remove, done)).Error : null,
            "drop" => (await c.Run(delete, line)).Error,
            "up" or "down" => (await c.Run(move, new MoveStepInput(line, verb == "up" ? -1 : 1))).Error,
            _ => Error.Invalid("invalid", "Unknown step."),
        };
        if (error is not null) return PageResult.From(error);
        await Load(c);
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        var model = new TaskModel(_v, _people, _areas, _labels, _texts, _me, _v.Today, _from, _canWrite, _mayAreas)
        {
            Ai = _ai is { Available: true }, AiOff = _ai is { Configured: true, Available: false }, Open = _open, SayFirst = _sayFirst,
        };
        page.Title("win.head").Place(_from.Split('?', '#')[0]).AddDialog(TaskForm.Dialog(model, Form, "win.head"));
        page.TitleOf(_v.Item.Title);
    }
}

/// <summary>The old address of the complete form: the window (<c>?from=</c> travels with it).</summary>
[Page("/items/{id:guid}/edit", "items.write")]
public sealed class ItemEditPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect("/items/" + (c.RouteGuid("id") ?? Guid.Empty).ToString("D") + "/window?pick=all&from=" + Uri.EscapeDataString(Back.Path(c.Query("from"), "/")));
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}
