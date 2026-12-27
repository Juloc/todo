using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>A new item: the one short form (B2), as a dialog of its own address (DIALOG-01). Its "Who" part (shared with, given to, rotation) is saved with the item.</summary>
// PERF-04: the form lists areas, people and labels, one more trip than the default
[Budget(Trips = 4)]
[Page("/items/new", "items.write")]
public sealed class ItemNewPage(ListAreas areas, ListPeople people, ListLabels labels, SetItemLabels setLabels, CheckItemLabels checkLabels, SaveItem save, ReadAiChoice aiChoice, Zones zones, TimeProvider time) : Page
{
    private AreaRow[] _areas = [];
    private PersonRow[] _people = [];
    private LabelRow[] _labels = [];
    private Guid _me;
    private string? _kind;
    private DateOnly? _day;
    private string? _who;
    private Guid? _area;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        _today = Days.Today(zones, c.Caller!, time);
        _kind = c.Query("kind");
        _day = Days.Parse(c.Query("day"));      // ?day=2026-12-14: the due day the form starts with (the link under a day of Upcoming)
        // ?who= and ?area=: the column whose "+" led here; the form preselects only what it offers this person
        _who = c.Query("who");
        _area = Guid.TryParse(c.Query("area"), out var column) ? column : null;
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var p = await c.Run(people, new Base.Service.None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
        var lb = await c.Run(labels, new None());
        if (!lb.Ok) { c.Fail(lb.Error!); return; }
        _labels = lb.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // the labels are checked before the item is saved: a refused label is a field error with nothing saved, so saving again never makes a second item
        var chosen = ItemForm.ReadLabels(form);
        if (chosen is { Length: > 0 } && await c.Run(checkLabels, new LabelsCheckInput(chosen)) is { Ok: false } refused) return PageResult.From(refused.Error!);
        var result = await c.Run(save, ItemForm.Read(form, null, 0, Days.Today(zones, c.Caller!, time)));
        if (!result.Ok) return PageResult.From(result.Error!);
        var at = "/items/" + result.Value.ToString("D");
        if (chosen is { Length: > 0 } && await c.Run(setLabels, new ItemLabelsInput(result.Value, chosen)) is { Ok: false } bad) return PageResult.From(bad.Error!);
        // milestone 5: an item saved without an area or without a size gets both proposed, when the person's switch is on and the AI can be used (never an error: the page there says what it can)
        if (string.IsNullOrEmpty(form.Get("area")) || string.IsNullOrEmpty(form.Get("minutes")))
            if (await c.Run(aiChoice, new None()) is { Ok: true } ai && ai.Value is { Available: true, Suggest: true }) return PageResult.Onward(at + "/fill-ai?auto=1", "hint.saved");
        return PageResult.Redirect(at, "hint.saved");
    }

    public override void Define(PageBody page) => page.Title("items.new").AddDialog(ItemForm.Dialog("items.new", "/items/new", "/items", Form, _areas, null, _people, _labels, _me, _today, _kind, _day, _who, _area));
}

/// <summary>Changing an item: the same form with what it holds, and the version it was read at (a change on another device meanwhile is 409).</summary>
// PERF-04: four reads of the form (areas, people, labels, the item), one more than the default: the labels are a list of their own; the item's read is a batch with its labels, one trip more (five)
[Budget(Calls = 4, Trips = 5)]
[Page("/items/{id:guid}/edit", "items.write")]
public sealed class ItemEditPage(ListAreas areas, ListPeople people, ListLabels labels, SetItemLabels setLabels, ReadItem read, SaveItem save, Zones zones, TimeProvider time) : Page
{
    private AreaRow[] _areas = [];
    private PersonRow[] _people = [];
    private LabelRow[] _labels = [];
    private ItemView _v = default!;
    private Guid _me;
    private string? _window;      // the task window that asked for the form: its way back

    public override async ValueTask Load(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _areas = a.Value;
        var p = await c.Run(people, new Base.Service.None());
        if (!p.Ok) { c.Fail(p.Error!); return; }
        _people = p.Value;
        var lb = await c.Run(labels, new None());
        if (!lb.Ok) { c.Fail(lb.Error!); return; }
        _labels = lb.Value;
        var r = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _v = r.Value;
        var from = Back.Path(c.Query("from"), "");
        _window = WayBack(from, _v.Item.Id);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(save, ItemForm.Read(form, id, int.TryParse(form.Get("version"), out var v) ? v : 0, Days.Today(zones, c.Caller!, time)));
        if (!result.Ok) return PageResult.From(result.Error!);
        if (ItemForm.ReadLabels(form) is { } chosen && await c.Run(setLabels, new ItemLabelsInput(id, chosen)) is { Ok: false } bad) return PageResult.From(bad.Error!);
        var window = Back.Path(c.Query("from"), "");
        return PageResult.Redirect(WayBack(window, id) ?? "/items/" + id.ToString("D"), "hint.saved");
    }

    // where the form was opened from and leads back to: the task's window or "Aufräumen"
    private static string? WayBack(string from, Guid item) =>
        from.StartsWith("/items/" + item.ToString("D") + "/window?", StringComparison.Ordinal) || from.StartsWith("/tidy?", StringComparison.Ordinal) ? from : null;

    public override void Define(PageBody page)
    {
        var own = "/items/" + _v.Item.Id.ToString("D");
        var action = own + "/edit" + (_window is null ? "" : "?from=" + Uri.EscapeDataString(_window));
        page.TitleOf(_v.Item.Title).AddDialog(ItemForm.Dialog("items.edit", action, _window ?? own, Form, _areas, _v, _people, _labels, _me, _v.Today, null, crossGoesBack: _window is not null, under: Steps(own)));
    }

    // opened from "Aufräumen" (its cards have no key of their own for it): the way to the AI's steps, which leads back there
    private LinkButton? Steps(string own) =>
        _window?.StartsWith("/tidy?", StringComparison.Ordinal) == true && _v.Item.Rule is null && _v.Item.Holds != "checklist"
            ? new LinkButton(own + "/steps-ai?from=" + Uri.EscapeDataString(_window), "tai.steps.link", ButtonKind.Quiet) { IconName = Ic.Spark }
            : null;
}

/// <summary>
/// The fields of an item, read and written once for both pages (the owner's mockup "New", 2026-12-09): at the top the choice of the kind (task, chore, checklist, project), under it only the fields of that kind: a chore its rhythm and its turns,
/// a checklist its lines, a project its steps in order. The base's <see cref="ShownWhen"/> shows and hides the fields by the chosen button (no script); without it every field shows and works. <c>?kind=</c> chooses the kind the dialog opens with.
/// A form that posts no <c>kind</c> (an older client, the AI's page) is read the old way, from <c>comes</c> and <c>holds</c>.
/// </summary>
internal static class ItemForm
{
    /// <summary>The labels the chooser shows ticked: after a failed post what was ticked (an empty choice when the chooser was on the form and nothing is ticked), else the saved ones.</summary>
    internal static Guid[] ChosenLabels(FormState state, Guid[] saved)
    {
        if (!state.Entered || state.Value("labels_set") != "1") return saved;
        return [.. state.Values("labels", []).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)];
    }

    private static readonly Choice[] Kinds = [new("task", "kind.task"), new("chore", "kind.chore"), new("list", "kind.list"), new("project", "kind.project")];      // words without icons: four of them fit a phone
    private static readonly Choice[] Comes = [new("after", "form.comes.after"), new("every", "form.comes.every"), new("weekdays", "form.comes.weekdays")];
    private static readonly Choice[] Priorities = [new("1", "form.priority.first"), new("2", "form.priority.normal"), new("3", "form.priority.last")];
    /// <summary>The five day buttons, one list for the item form and the bulk "Move" dialog.</summary>
    internal static readonly Choice[] DayChoices = [new("today", "form.day.today"), new("tomorrow", "form.day.tomorrow"), new("weekend", "form.day.weekend"), new("nextweek", "form.day.nextweek"), new("date", "form.day.pick")];
    /// <summary>The form's day buttons: an item without a day says so, else the first button looks chosen. Five fit on a phone, so the Monday stays with "Move" (and with the date here).</summary>
    private static readonly Choice[] FormDays = [new("none", "form.day.none"), .. DayChoices.Where(c => c.Value != "nextweek")];
    private static readonly Choice[] Units = [new("day", "form.unit.day"), new("week", "form.unit.week"), new("month", "form.unit.month")];

    /// <summary>The kind an item is, as the form names it.</summary>
    public static string KindOf(ItemRow? i) => i?.Kind ?? "task";

    public static ItemInput Read(FormData form, Guid? id, int version, DateOnly? today = null)
    {
        var days = 0;
        for (var d = 0; d < 7; d++) if (form.Get("d" + (d + 1)) is "1" or "on" or "true") days |= 1 << d;
        static int? Int(string s) => int.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        var kind = form.Get("kind") is "task" or "chore" or "list" or "project" ? form.Get("kind") : null;
        string comes;
        string? holds;
        string[]? lines = null;
        if (kind is null)
        {
            comes = form.Get("comes") is { Length: > 0 } k ? k : "after";
            holds = form.Get("holds") is { Length: > 0 } hold && hold != "none" ? hold : null;
        }
        else
        {
            comes = kind == "chore" ? (form.Get("comes") is "every" or "weekdays" ? form.Get("comes") : "after") : "once";
            holds = kind == "list" ? "checklist" : kind == "project" ? "project" : null;
            if (holds is not null) lines = ReadLines(form.Get(kind == "project" ? "steps" : "lines"));
        }
        var chosen = today is { } t ? DayChoice.Resolve(form.Get("dayq"), t) : null;      // a day button wins over the date field
        if (kind == "chore") chosen = null;      // F34: a chore has "Erster Tag" only (its day buttons are not shown, so what they carry is not asked)
        var who = ForWhom.Parse(form.Get("who"), kind == "chore" || (kind is null && comes != "once"));      // C03: the one "Für wen?"
        return new ItemInput(id, version, form.Get("title"), form.Get("note"), who is { } w0 ? w0.Household : form.Get("whose") != "mine", Guid.TryParse(form.Get("area"), out var a) ? a : null,
            comes, Int(form.Get("n")), form.Get("unit"), days, comes == "once" ? Days.Parse(form.Get("starts")) : chosen ?? Days.Parse(form.Get("starts")), comes == "once" ? form.Get("dayq") == "none" ? null : chosen ?? Days.Parse(form.Get("due")) : Days.Parse(form.Get("due")), Int(form.Get("minutes")), ReadWho(form, comes, who),
            KeepWhose: id is not null && string.IsNullOrEmpty(form.Get("whose")) && who is null,
            Holds: holds,
            Priority: Int(form.Get("priority")) ?? 2, MinPart: Int(form.Get("min_part")), Splittable: form.Get("splittable") == "1", NotBefore: Days.Parse(form.Get("not_before")), NoReminder: form.Get("no_reminder") == "1",
            DueTime: TimeOnly.TryParseExact(form.Get("time"), ["HH:mm", "H:mm", "HH:mm:ss"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at : null,
            NewLines: lines);      // the dialog of a shared person has neither "whose" nor the area: they stay as they are
    }

    /// <summary>The labels the form chose, or null when it carries no label chooser (an older client, the AI's page): then the labels stay as they are. A label the person may not use is refused by <see cref="SetItemLabels"/>.</summary>
    public static Guid[]? ReadLabels(FormData form)
    {
        if (form.Get("labels_set") != "1") return null;
        var ids = new List<Guid>();
        foreach (var v in form.GetAll("labels")) if (Guid.TryParse(v, out var g) && !ids.Contains(g)) ids.Add(g);
        return [.. ids];
    }

    /// <summary>The lines or steps of a textarea: one per line, empty ones dropped, in the order written.</summary>
    private static string[] ReadLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var list = new List<string>();
        foreach (var line in text.Split('\n')) if (line.Trim() is { Length: > 0 } t) list.Add(t);
        return [.. list];
    }

    /// <summary>
    /// The "Who" part of a post: the sharing only when the form asked for it (<c>shared=1</c> is posted with the list, so an empty list means "nobody" and an absent one "leave it"), who it is given to, and
    /// the rotation in the order the form posted it (the order of its list, by name). The rotation field is hidden for a task, so what was ticked in it is dropped.
    /// </summary>
    private static ItemWho ReadWho(FormData form, string comes, ForWhom? who)
    {
        static Guid[] Ids(IReadOnlyList<string> values)
        {
            var ids = new List<Guid>(values.Count);
            foreach (var v in values) if (Guid.TryParse(v, out var g) && !ids.Contains(g)) ids.Add(g);
            return [.. ids];
        }
        var share = form.Get("shared") == "1" ? Ids(form.GetAll("share")) : null;
        if (who is { } chosen) return new ItemWho(share, chosen.Assignee, chosen.Rota && comes != "once" ? Ids(form.GetAll("rota")) : []);      // the one chooser decides; the rotation list counts only for Reihum
        return new ItemWho(share, Guid.TryParse(form.Get("assignee"), out var given) ? given : null, comes == "once" ? [] : Ids(form.GetAll("rota")));
    }

    /// <summary>
    /// Is the item a private one of another person that is only shared with the writer? Then the form shows neither "whose", the area nor the sharing: only the owner decides those (owner, 2026-12-04).
    /// </summary>
    public static bool Foreign(ItemView? v) => v is not null && !v.Item.Household && !v.Mine;

    public static DialogCard Dialog(string titleKey, string action, string closeHref, FormState state, AreaRow[] areas, ItemView? v, PersonRow[] people, LabelRow[] labels, Guid me, DateOnly today, string? kindAsked, DateOnly? dayAsked = null, string? whoAsked = null, Guid? areaAsked = null, bool crossGoesBack = false, IComponent? under = null)
    {
        var (form, end) = Parts(action, closeHref, state, areas, v, people, labels, me, today, kindAsked, dayAsked, whoAsked, areaAsked);
        return new DialogCard(titleKey, closeHref, under is null ? [form] : [form, under], [], end, 'm') { CrossGoesBack = crossGoesBack };
    }

    private static (IComponent Form, IComponent[] End) Parts(string action, string closeHref, FormState state, AreaRow[] areas, ItemView? v, PersonRow[] people, LabelRow[] labels, Guid me, DateOnly today, string? kindAsked, DateOnly? dayAsked = null, string? whoAsked = null, Guid? areaAsked = null)
    {
        const string id = "item-form";
        var i = v?.Item;
        var kind = i is not null ? KindOf(i) : kindAsked is "task" or "chore" or "list" or "project" ? kindAsked : "task";
        var areaChoices = new Choice[areas.Length + 1];
        areaChoices[0] = new Choice("", "form.no_area");
        for (var k = 0; k < areas.Length; k++) areaChoices[k + 1] = new Choice(areas[k].Id.ToString("D"), "form.area_name", areas[k].Icon, areas[k].Name);
        var weekdays = new IComponent[7];
        for (var d = 0; d < 7; d++) weekdays[d] = new FormCheck("d" + (d + 1), Components.Bits.WeekdayKeys[d], state, i?.Rule is { Kind: "weekdays" } r && (r.Days & (1 << d)) != 0);
        var foreign = Foreign(v);
        var others = new List<CheckRow>(people.Length);
        var every = new List<CheckRow>(people.Length);
        var rotaNow = v?.Rota ?? [];
        var mayHave = 0;
        var whoChoices = new List<Choice> { new(ForWhom.HouseholdValue, "form.household"), new(ForWhom.MineValue, "form.who.me") };
        var privateItem = i is not null && !i.Household;      // its owner's chooser: only me, the people it may be given to (the owner and who it is shared with), rotation
        var given = new List<Choice> { new("", "form.assignee.nobody") };       // a shared person's dialog (foreign): only who it is given to
        foreach (var p in people)
        {
            var pid = p.Id.ToString("D");
            if (p.Id != me) others.Add(new CheckRow(pid, null, v is not null && Array.Exists(v.Shared, x => x.Id == p.Id), p.Name));
            given.Add(new Choice(pid, "form.person_name", null, p.Name));
            if (privateItem && p.Id != me && !Array.Exists(v!.Shared, x => x.Id == p.Id)) continue;      // a private item is given only to its owner and the people it is shared with (Who.MayHave)
            mayHave++;
            every.Add(new CheckRow(pid, null, rotaNow.Length == 0 || Array.Exists(rotaNow, x => x.User == p.Id), p.Name));      // a new rotation starts with everybody
            whoChoices.Add(new Choice(privateItem ? ForWhom.MinePersonPrefix + pid : pid, "form.person_name", null, p.Name));
        }
        if (mayHave > 1) whoChoices.Add(new Choice(privateItem ? ForWhom.MineRotaValue : ForWhom.RotaValue, "form.who.rota"));

        // one calm column (F22), the short form (docs/PLAN-daily-use.md, slice B 5): kind, title, for a chore "how often" at once (F34), the day, time, area, for whom, labels; "More" holds the rest
        var dayFirst = i is null && dayAsked is { } asked ? asked : i?.Kind == "chore" ? i.StartsOn : i?.DueOn;
        var dayChoice = DayChoice.Of(dayFirst, today);
        var dueText = (i is null ? dayAsked : i.DueOn) is { } dd ? Days.Text(dd) : "";
        var startsText = (i is null ? dayAsked : i.StartsOn) is { } sd ? Days.Text(sd) : "";
        FormControl Title() => new FormControl("title", "form.title", state, maxLength: 200, start: i?.Title ?? "").Required().Hints("off");
        var col = new List<IComponent>
        {
            new ShownWhen(state, "kind", ["chore"],
                new FormSegmented("comes", "form.comes", state, Comes, i?.Rule?.Kind is { } rk and not "once" ? rk : "after"),
                new El(Tag.Div,
                    new FormControl("n", "form.n", state, ControlKind.Number, start: (i?.Rule?.N ?? 7).ToString(System.Globalization.CultureInfo.InvariantCulture)).Range("1", "365"),
                    new ShownWhen(state, "comes", ["weekdays"], new FormSelect("unit", "form.unit", state, Units, i?.Rule?.Unit ?? "day")) { Not = true }).Class("form-row"),
                new ShownWhen(state, "comes", ["weekdays"], new El(Tag.Div, [new El(Tag.P, new T("form.weekdays")).Class("field-label"), new El(Tag.Div, weekdays).Class("weekday-checks")]).Class("field"))),
            new ShownWhen(state, "kind", ["chore"], new FormSegmented("dayq", "form.day", state, FormDays, dayChoice.Length > 0 ? dayChoice : "none")) { Not = true },
            // the day stands beside the time, so picking "date" moves nothing and the form of a chore fits a computer's window
            new FieldPair(
                new FormControl("time", "form.time", state, ControlKind.Time, start: i?.Time?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? ""),
                new El(Tag.Div,
                    new ShownWhen(state, "kind", ["chore"], new ShownWhen(state, "dayq", ["date"], new FormControl("due", "form.day.date", state, ControlKind.Date, start: dueText))) { Not = true },
                    new ShownWhen(state, "kind", ["chore"], new FormControl("starts", "form.starts", state, ControlKind.Date, start: startsText)))),
        };
        if (!foreign)
        {
            // side by side, so the short form stands without scrolling on a computer
            col.Add(new FieldPair(
                new FormSelect("who", "form.who", state, [.. whoChoices], i is null && whoChoices.Exists(x => x.Value == whoAsked) ? whoAsked! : ForWhom.Start(i is null || i.Household, i?.AssigneeId, i?.Rotates ?? false)) { Dropdown = true },
                new FormSelect("area", "form.area", state, areaChoices, (i is null && Array.Exists(areas, a => a.Id == areaAsked) ? areaAsked : v?.AreaId)?.ToString("D") ?? "") { Dropdown = true }));
            if (every.Count > 1) col.Add(new ShownWhen(state, "kind", ["chore"], new ShownWhen(state, "who", [ForWhom.RotaValue], new CheckList("rota", "form.rota", state, [.. every]), new InfoTip("rota-tip", "form.rota_hint"))));
        }
        else col.Add(new FormSelect("assignee", "form.who", state, [.. given], i?.AssigneeId?.ToString("D") ?? ""));
        if (labels.Length > 0) col.Add(new LabelChoice("labels", "form.labels", labels, ItemForm.ChosenLabels(state, v?.Labels?.Select(l => l.LabelId).ToArray() ?? [])));
        if (i is null)          // a new checklist or project: its lines or steps typed at once (an existing one has its own list on its page)
        {
            col.Add(new ShownWhen(state, "kind", ["list"], new FormControl("lines", "form.lines", state, ControlKind.Multiline, maxLength: 20000, start: "").LabelHidden("form.lines_ph")));
            col.Add(new ShownWhen(state, "kind", ["project"], new FormControl("steps", "form.steps", state, ControlKind.Multiline, maxLength: 20000, start: "").LabelHidden("form.steps_ph")));
        }
        // "More" (details, no script): note, duration, sharing, priority, the planning group and the reminder switch (the calendar plans with these; each stands once, its help only as an InfoTip)
        var planned = v?.Planning is { } pl && (pl.Priority != 2 || pl.MinPart is not null || pl.Splittable || pl.NotBefore is not null || pl.NoReminder);
        var more = new List<IComponent>
        {
            new FormControl("note", "form.note", state, ControlKind.Multiline, maxLength: 2000, start: v?.Note ?? ""),
            new FormControl("minutes", "form.minutes", state, ControlKind.Number, start: i?.Minutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Range("1", "600"),
        };
        if (!foreign && others.Count > 0) more.Add(new ShownWhen(state, "who", [ForWhom.MineValue], new CheckList("share", "form.share", state, [.. others]), new HiddenField("shared", "1")));      // C03: sharing only in "More", only for a private item
        more.Add(new El(Tag.Div,
            new El(Tag.P, new T("form.planning")).Class("section-title"),
            new El(Tag.Div,
                new FormSelect("priority", "form.priority", state, Priorities, (v?.Planning?.Priority ?? 2).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new FormControl("min_part", "form.min_part", state, ControlKind.Number, start: v?.Planning?.MinPart?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Range("1", "600"),
                new FormControl("not_before", "form.not_before", state, ControlKind.Date, start: v?.Planning?.NotBefore is { } early ? Days.Text(early) : "")).Class("form-trio"),
            new El(Tag.Div,
                Tip.Beside(new FormSwitch("splittable", "form.splittable", state, v?.Planning?.Splittable ?? false), "splittable-tip", "form.splittable_hint"),
                Tip.Beside(new FormSwitch("no_reminder", "form.no_reminder", state, v?.Planning?.NoReminder ?? false), "no-reminder-tip", "form.no_reminder_hint")).Class("plan-switches")).Class("plan-group").Class("stack"));
        col.Add(new MoreFold(!string.IsNullOrEmpty(v?.Note) || i?.Minutes is not null || planned, [.. more]));
        var fields = new List<IComponent>
        {
            // the title comes first: the dialog puts the cursor into its first field
            i is null ? Title().Autofocus() : Title(),
            new FormSegmented("kind", "form.kind", state, Kinds, kind),
            new El(Tag.Div, [.. col]).Class("stack"),
        };
        if (i is not null) fields.Add(new HiddenField("version", i.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return (new Form(action, [.. fields]) { Id = id, Layout = "stack", Guard = true },
            [new LinkButton(closeHref, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(i is null ? "form.add" : "common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]);
    }
}

/// <summary>"More" under a short form: a <c>details</c> (no script) that holds the rarer fields; it starts open when one of them already has a value.</summary>
internal sealed class MoreFold(bool open, params IComponent[] body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Details); h.Class("form-more"u8); if (open) h.Set(Attr.Of("open"), "");
        h.Open(Tag.Summary); h.T("form.more"); h.Close(Tag.Summary);
        h.Open(Tag.Div); h.Class("stack"u8);
        foreach (var c in body) c.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Details);
    }
}

/// <summary>
/// The label chooser of the item form: one check box per label the person may use (the household's and their own), each as its label badge. <c>labels_set=1</c> says the chooser was on the form, so an empty choice means "no labels"
/// and an absent one "leave them" (<see cref="ItemForm.ReadLabels"/>).
/// </summary>
internal sealed class LabelChoice(string name, string labelKey, LabelRow[] labels, Guid[] on) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, labelKey); h.Class("label-checks"u8);
        foreach (var l in labels)
        {
            var value = l.Id.ToString("D");
            var ticked = Array.IndexOf(on, l.Id) >= 0;
            h.Open(Tag.Label); h.Class("check"u8);
            h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); if (ticked) h.Flag(Attr.Checked);
            h.Open(Tag.Span); Badge.OfCategory(l.Name, l.Colour).Write(ref h); h.Close(Tag.Span);
            h.Close(Tag.Label);
        }
        h.Close(Tag.Div);
        new HiddenField("labels_set", "1").Write(ref h);
        h.Close(Tag.Div);
    }
}
