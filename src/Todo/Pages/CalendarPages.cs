using System.Globalization;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Settings, Calendar (docs/ARCHITECTURE.md, section 9): the person's switch "Plan my items in the calendar" (off until it is turned on), whether a calendar is connected at all, and for an administrator the way to the import of calendar's
/// tasks. The switch lets the connected calendar read the person's open items and report what it planned and what was done; calendar finds a person by the hub's <c>sub</c>, so it works for a person who signs in through the hub. One service call.
/// </summary>
[Page("/settings/calendar", "items.read")]
public sealed class CalendarPage(ReadPlanSwitch read, SavePlanSwitch save) : Page
{
    private PlanSwitch _switch = new(false, false, false);
    private bool _admin;

    public override async ValueTask Load(PageContext c)
    {
        _admin = c.Allows(BasePermissions.Settings);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _switch = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, form.Get("on") == "1");
        return result.Ok ? PageResult.Redirect("/settings/calendar", "hint.calendar_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("calendar.title").Sub("calendar.sub").Layout("narrow stack");
        // only what is not in order, and one thing at a time: without a calendar nothing else matters yet
        if (!_switch.Connected) page.Add(new Notice("", new T("calendar.not_connected"), _admin ? GBits.Cluster(new LinkButton("/settings/connections", "settings.to_connections", ButtonKind.Tonal) { IconName = Ic.Link }) : new Text("")));
        else if (!_switch.Hub) page.Add(new Notice("warn", new T("calendar.no_hub"), GBits.Cluster(new LinkButton("/account", "settings.to_account", ButtonKind.Tonal) { IconName = Ic.User })));
        page.Add(new Card("calendar.switch_title", new Form("/settings/calendar", Tip.Beside(new FormSwitch("on", "calendar.switch", Form, _switch.On), "switch-tip", "calendar.switch_hint")) { Id = "calendar-form", Autosave = true }));
        if (_admin)
            page.Add(new ActionBar(null, null, new LinkButton("/settings/calendar/import", "calendar.import_go", ButtonKind.Tonal) { IconName = Ic.Download }));
    }
}

/// <summary>
/// The import of calendar 0.2.0's tasks, once (docs/DECISIONS.md, 2026-12-04), for an administrator: first the file of calendar's export (JSON, at most 1 MB), then a preview with the counts per calendar person and a choice of the person of the
/// household each one goes to (or skip), then the import in one transaction after a fresh confirmation. The file is kept on the server for the preview (one per administrator, a day), so it is never sent twice. Calls: the preview, the import.
/// </summary>
[Page("/settings/calendar/import", BasePermissions.Settings)]
public sealed class CalendarImportPage(ReadCalendarImport read, RunCalendarImport run) : Page
{
    private const string Path = "/settings/calendar/import";

    private ImportPreview? _preview;
    private string? _error;

    public override async ValueTask Load(PageContext c)
    {
        var shown = c.Query("error");
        _error = shown is { Length: > 0 and <= 40 } && shown.StartsWith("calendar.", StringComparison.Ordinal) ? shown : null;
        if (c.QueryGuid("stage") is not { } stage) return;
        var r = await c.Run(read, stage);
        if (r.Ok) _preview = r.Value;
        else if (r.Error!.Kind == ErrorKind.NotFound) _error = "calendar.stage_gone";
        else if (r.Error.Code.StartsWith("calendar.", StringComparison.Ordinal)) _error = r.Error.Code;
        else c.Fail(r.Error);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("stage"), out var stage)) return PageResult.Redirect(Path + "?error=calendar.stage_gone");
        var map = new Dictionary<Guid, Guid>();
        var n = int.TryParse(form.Get("n"), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? Math.Min(count, CalendarFile.MaxPeople) : 0;
        for (var k = 0; k < n; k++)
            if (Guid.TryParse(form.Get("from_" + k), out var from) && Guid.TryParse(form.Get("to_" + k), out var to)) map[from] = to;
        var result = await c.Run(run, new RunImportInput(stage, map));
        if (result.Ok)
        {
            var r = result.Value;
            return PageResult.Redirect("/settings/calendar", "hint.calendar_imported", [("n", r.Items), ("done", r.Done), ("there", r.AlreadyThere)]);
        }
        if (result.Error!.Kind == ErrorKind.NotFound) return PageResult.Redirect(Path + "?error=calendar.stage_gone");
        if (result.Error.Code.StartsWith("calendar.", StringComparison.Ordinal)) return PageResult.Redirect(Path + "?error=" + result.Error.Code);
        return PageResult.From(result.Error);
    }

    public override void Define(PageBody page)
    {
        page.Title("calendar.import_go").Sub("calendar.import_sub").Layout("narrow stack").FitBarTitle();
        if (_error is not null) page.Add(new CalendarError(_error));
        if (_preview is null)
        {
            page.Add(new Card(null, new El(Tag.P, new T("calendar.import_how")).Class("muted"),
                new FileDrop("/settings/calendar/import/file", "file") { Accept = ".json,application/json", HintKey = "calendar.file_hint", Id = "calendar-file" }));
            return;
        }
        var p = _preview;
        if (p.AlreadyThere > 0) page.Add(new Notice("warn", new Say("calendar.there", ("n", p.AlreadyThere.ToString(CultureInfo.InvariantCulture)))));
        if (p.Shortened > 0) page.Add(new Notice("", new Say("calendar.shortened", ("n", p.Shortened.ToString(CultureInfo.InvariantCulture)))));
        var fields = new List<IComponent> { new HiddenField("stage", p.Stage.ToString("D")), new HiddenField("n", p.Counts.Length.ToString(CultureInfo.InvariantCulture)) };
        var choices = new List<Choice> { new("", "calendar.skip_person") };
        foreach (var person in p.People) choices.Add(new Choice(person.Id.ToString("D"), "form.person_name", null, person.Name));
        for (var k = 0; k < p.Counts.Length; k++)
        {
            var count = p.Counts[k];
            // a calendar person is mapped to the person of the same name when there is one, else nobody: the administrator decides
            var same = p.People.FirstOrDefault(x => string.Equals(x.Name, count.Person.Name, StringComparison.OrdinalIgnoreCase));
            fields.Add(new HiddenField("from_" + k, count.Person.Id.ToString("D")));
            fields.Add(new El(Tag.P, new El(Tag.B, new Text(count.Person.Name)), new Text(" "),
                new Say("calendar.counts", ("open", N(count.Open)), ("done", N(count.Done)), ("dropped", N(count.Dropped)), ("areas", N(count.Areas)))));
            fields.Add(new FormSelect("to_" + k, "calendar.map_to", Form, [.. choices], same?.Id.ToString("D") ?? ""));
        }
        fields.Add(new Button("calendar.import_run", ButtonKind.Primary) { IconName = Ic.Check });
        page.Add(new Card("calendar.preview_title", new Form(Path, [.. fields]) { Layout = "stack" }));
        page.Add(new El(Tag.P, new T("calendar.import_rules")).Class("muted").Class("small"));
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A refusal of the import page: a code of the page (<c>calendar.…</c>) that has a text, else the plain "that did not work". Never any word that came from the address.</summary>
internal sealed class CalendarError(string code) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("notice"u8); h.Class("danger"u8); h.Set(Attr.Role, "alert");
        Icon.Write(ref h, Ic.XCircle);
        h.Open(Tag.Div); h.Class("notice-text"u8);
        if (!h.TryT("err." + code)) h.T("calendar.err_generic");
        h.Close(Tag.Div); h.Close(Tag.Div);
    }
}

/// <summary>The upload of the file of calendar's export (the card of the import page): administrators only, JSON only, the cap of <see cref="CalendarFile.MaxBytes"/>, strict UTF-8. The file is checked and kept for the preview by <see cref="StageCalendarImport"/>; a failure leads back with a code that has a text.</summary>
[Page("/settings/calendar/import/file", BasePermissions.Settings, PostOnly = true, MaxBody = CalendarFile.MaxBytes + 64 * 1024)]
public sealed class CalendarImportUploadPage(StageCalendarImport stage) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    private static PageResult Back(string code) => PageResult.Redirect("/settings/calendar/import?error=" + code);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var files = c.Request.Form.Files;
        if (files.Count != 1 || files[0].Length == 0) return Back("calendar.file_missing");
        var file = files[0];
        if (!file.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return Back("calendar.file_type");
        if (file.Length > CalendarFile.MaxBytes) return Back("calendar.file_big");
        string text;
        try
        {
            await using var stream = file.OpenReadStream();
            var buffer = new byte[CalendarFile.MaxBytes + 1];
            var n = 0;
            while (n < buffer.Length && await stream.ReadAsync(buffer.AsMemory(n), c.Ct) is > 0 and var got) n += got;
            if (n > CalendarFile.MaxBytes) return Back("calendar.file_big");
            text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer, 0, n);
        }
        catch (System.Text.DecoderFallbackException) { return Back("calendar.file_json"); }
        var result = await c.Run(stage, text);
        if (result.Ok) return PageResult.Redirect("/settings/calendar/import?stage=" + result.Value.ToString("D"));
        return Back(result.Error!.Code.StartsWith("calendar.", StringComparison.Ordinal) ? result.Error.Code : "calendar.err_generic");
    }
}
