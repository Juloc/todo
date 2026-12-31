using System.Globalization;
using System.Text.Json;
using Base.Core;
using Base.Ui;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>What the window needs: the item (null: a new one), the choices, what the person may do, and how a new one starts.</summary>
internal sealed record TaskModel(ItemView? Item, PersonRow[] People, AreaRow[] Areas, LabelRow[] Labels, TextSet Texts, Guid Me, DateOnly Today, string From, bool CanWrite, bool MayAreas)
{
    /// <summary>The AI can be used; <see cref="AiOff"/>: it is set up but not switched on for this person.</summary>
    public bool Ai { get; init; }
    public bool AiOff { get; init; }
    public string Kind { get; init; } = "task";
    public DateOnly? Day { get; init; }
    public string Who { get; init; } = ForWhom.MineValue;
    public Guid? Area { get; init; }
    /// <summary>The row that stands open (<c>due</c>, <c>time</c>, <c>repeat</c>, <c>area</c>, <c>who</c>, <c>labels</c>, <c>more</c>), from an old address.</summary>
    public string Open { get; init; } = "";
}

/// <summary>
/// The one window of a task, new and changed (docs/DECISIONS.md, 2026-12-28): title with its ring and star, the kind, the facts as rows that open where they stand, the steps, the note, "Mehr" and one key at the foot.
/// Only <see cref="Read"/> reads what it posts. Everything works without script; <c>p/TaskForm.js</c> adds the marks of the words, Enter and the values of the rows.
/// </summary>
internal static class TaskForm
{
    public const string FormId = "task-form";
    private const string DoneId = "win-done", DeleteId = "win-delete", AwayId = "win-archive", TodayId = "win-today";

    private static readonly Choice[] Kinds = [new("task", "kind.task"), new("list", "kind.list"), new("project", "kind.project")];
    private static readonly string[] Presets = ["once", "1-day", "1-week", "2-week", "1-month", "12-month"];
    private static readonly Tile[] Rhythms =
        [new("once", "win.never"), new("1-day", "rule.every.day.one"), new("1-week", "rule.every.week.one"), new("2-week", "win.two_weeks"), new("1-month", "rule.every.month.one"), new("12-month", "rule.every.year"), new("own", "win.own")];
    private static readonly Choice[] Units = [new("day", "form.unit.day"), new("week", "form.unit.week"), new("month", "form.unit.month")];
    private static readonly Choice[] Froms = [new("every", "win.from.every"), new("after", "win.from.after")];
    private static readonly Choice[] Priorities = [new("2", "form.priority.normal"), new("3", "form.priority.last")];

    /// <summary>The kind the window shows for an item: a repeating one is a task with its rhythm.</summary>
    public static string KindOf(ItemRow i) => i.Holds switch { "project" => "project", "checklist" => "list", _ => "task" };

    /// <summary>A private item of another person that is only shared with the reader: only the owner files it and shares it.</summary>
    public static bool Foreign(ItemView? v) => v is not null && !v.Item.Household && !v.Mine;

    /// <summary>What the window posted, read once. A text that is no day, time or number is named in <see cref="TaskInput.Bad"/>.</summary>
    public static TaskInput Read(FormData form, Guid? id)
    {
        List<string> bad = [];
        int? Int(string name)
        {
            var s = form.Get(name);
            if (s.Length == 0) return null;
            if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return n;
            bad.Add(name);
            return null;
        }
        DateOnly? Day(string name)
        {
            var s = form.Get(name);
            if (s.Length == 0) return null;
            if (Days.Parse(s) is { } d) return d;
            bad.Add(name);
            return null;
        }
        static Guid? One(string s) => Guid.TryParse(s, out var g) ? g : null;
        static Guid[] Ids(IReadOnlyList<string> values) => [.. values.Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct()];

        TimeOnly? time = null;
        if (form.Get("time") is { Length: > 0 } at)
        {
            if (TimeOnly.TryParseExact(at, ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) time = t;
            else bad.Add("time");
        }
        var weekdays = 0;
        foreach (var posted in form.GetAll("wd"))
            if (int.TryParse(posted, NumberStyles.None, CultureInfo.InvariantCulture, out var d) && d is >= 1 and <= 7) weekdays |= 1 << (d - 1);
        // the fields for new steps: a checklist or project has "s0, s1, …", a task's folded ones "t0, …"
        List<string> steps = [];
        foreach (var prefix in new[] { "s", "t" })
            for (var k = 0; k <= ReadItem.LineCap; k++)
                if (form.Get(StepName(prefix, k)).Trim() is { Length: > 0 } step) steps.Add(step);
        var kind = form.Get("kind") is "list" or "project" ? form.Get("kind") : "task";
        var repeat = form.Get("repeat") is { Length: > 0 } rep ? rep : "once";
        return new TaskInput(id, Int("version") ?? 0, form.Get("title"), form.Get("note"), (form.Get("star") == "1") != (form.Get("flip") == "1"), kind, Day("due"), time, Days.Parse(form.Get("was")),
            repeat, repeat == "own" ? Int("n") : null, form.Get("unit") is { Length: > 0 } u ? u : "day", weekdays, form.Get("from") == "after",
            form.Get("who"), One(form.Get("assignee")), form.Get("shared") == "1" ? Ids(form.GetAll("share")) : null, Ids(form.GetAll("rota")),
            One(form.Get("area")), form.Get("newarea").Trim(), Ids(form.GetAll("labels")), form.Get("newlabel").Trim(),
            Int("minutes"), Int("priority") ?? 2, Int("min_part"), Day("not_before"), form.Get("splittable") == "1", form.Get("no_reminder") == "1", [.. steps],
            [.. bad], form.Get("who0"), One(form.Get("area0")), Days.Parse(form.Get("day0")));
    }

    private static string StepName(string prefix, int k) => prefix + k.ToString(CultureInfo.InvariantCulture);

    /// <summary>The window over the list it came from. <paramref name="state"/> is the page's form state: what was typed stays after a refused save.</summary>
    public static DialogCard Dialog(TaskModel m, FormState state, string titleKey)
    {
        var v = m.Item;
        var i = v?.Item;
        var writes = m.CanWrite;
        var step = v?.Parent is not null;
        var back = m.From + (i is null || m.From.Contains('#') ? "" : "#item-" + i.Id.ToString("D"));
        List<IComponent> body = [], after = [];
        List<IComponent> end = [];
        var menu = Menu(m, back, after);
        var ring = writes && v is not null ? Ring(m, back, after) : null;
        var wide = v is { Lines.Length: > 0 } || (v is null ? m.Kind != "task" : KindOf(i!) != "task");

        if (!writes || step)
        {
            body.Add(new El(Tag.Div, ring is null ? [new El(Tag.H2, new Text(i!.Title)).Class("section-title").Class("grow")] : [ring, new El(Tag.H2, new Text(i!.Title)).Class("section-title").Class("grow")]).Class("line"));
            if (menu is not null) body.Add(new El(Tag.Div, menu).Class("line").Class("end"));
            body.Add(new FoldRows([.. Fixed(m)]));
            if (v!.Lines.Length > 0) body.Add(new RowList(v.Lines.Select(l => new Base.Ui.ListRow(new Lead(l.State == "done" ? Ic.CheckCircle : Ic.Clock), new Text(l.Title), null, []))));
            if (v.Note.Length > 0) body.Add(new El(Tag.P, new Text(v.Note)));
        }
        else
        {
            var action = (i is null ? "/items/new" : "/items/" + i.Id.ToString("D") + "/window") + "?from=" + Uri.EscapeDataString(m.From);
            var fields = new List<IComponent>
            {
                // the first button of a form is what Enter presses: without this one it would press a key of a step or the AI
                new El(Tag.Button).Set(Attr.Type, "submit").Flag(Attr.Hidden),
                Head(m, state, ring),
                new El(Tag.Div, menu is null ? [Grow(new FormSegmented("kind", "form.kind", state, Kinds, i is null ? m.Kind : KindOf(i)))] : [Grow(new FormSegmented("kind", "form.kind", state, Kinds, i is null ? m.Kind : KindOf(i))), menu]).Class("line"),
            };
            var (first, second) = Rows(m, state);
            var steps = Steps(m, state);
            var note = new MarkedField("note", "form.note", Seeded(state, m)) { Grows = true, MaxLength = 2000, PlaceholderKey = "win.note_field" };
            var more = More(m, state);
            if (wide) fields.Add(new DialogCols([new FoldRows([.. first, .. second])], [.. steps, note, more]) { LateColumns = true });
            else
            {
                fields.Add(new DialogCols([new FoldRows([.. first])], [new FoldRows([.. second])]) { LateColumns = true });
                fields.AddRange(steps);
                fields.Add(note);
                fields.Add(more);
            }
            if (i is null)
            {
                fields.Add(new HiddenField("who0", m.Who));
                fields.Add(new HiddenField("area0", m.Area?.ToString("D") ?? ""));
                fields.Add(new HiddenField("day0", m.Day is { } d0 ? Days.Text(d0) : ""));
            }
            else
            {
                fields.Add(new HiddenField("version", i.Version.ToString(CultureInfo.InvariantCulture)));
                fields.Add(new HiddenField("was", (v!.Due ?? i.DueOn) is { } shown ? Days.Text(shown) : ""));
            }
            body.Add(new Form(action, [.. fields]) { Id = FormId, Layout = "stack", Guard = true });
            body.AddRange(after);
            end.Add(new Button(i is null ? "qa.create" : "common.save", ButtonKind.Primary) { FormId = FormId, IconName = i is null ? Ic.Plus : Ic.Check, Size = ButtonSize.Large });
        }
        if (!writes || step) body.AddRange(after);
        body.Add(new TaskScript());
        return new DialogCard(titleKey, m.From, [.. body], [], [.. end], wide ? 'l' : 'm');
    }

    private static El Grow(IComponent c) => new El(Tag.Div, c).Class("grow");

    // the title and the note hold the stored words until something is posted (the kit's marked field has no start value of its own)
    private static FormState Seeded(FormState state, TaskModel m) =>
        state.Entered ? state : FormState.Failed(new Dictionary<string, string> { ["title"] = m.Item?.Item.Title ?? "", ["note"] = m.Item?.Note ?? "" }, new Dictionary<string, string>(), focus: false);

    /// <summary>The ring that ticks (as in the list), the title, the star.</summary>
    private static IComponent Head(TaskModel m, FormState state, IComponent? ring)
    {
        var i = m.Item?.Item;
        // the AI takes the words typed here; a person who has not switched it on is led to the switch
        IComponent? ai = i is not null ? null
            : m.Ai ? new Button("tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark, FormAction = "/ai/new", IconOnly = true, NoValidate = true }
            : m.AiOff ? new LinkButton("/ai/new", "tai.entry", ButtonKind.Tonal) { IconName = Ic.Spark, IconOnly = true, Dialog = true }
            : null;
        var title = new MarkedField("title", "form.title", Seeded(state, m)) { Grows = true, Send = ai, PlaceholderKey = i is null ? "qa.placeholder" : "form.title", MaxLength = i is null ? TaskInput.LineMax : 200, Required = true };
        // the same star as in the list, without a plate; the script turns it, without script its press saves it turned
        var starred = state.Entered ? state.Value("star", "0") == "1" : i?.Priority == 1;
        var star = new StarToggle(starred, new Button("list.important", ButtonKind.Quiet) { IconName = "star", IconOnly = true, Name = "flip", Value = "1", NoValidate = true }, new HiddenField("star", starred ? "1" : "0"));
        List<IComponent> parts = [];
        if (ring is not null) parts.Add(ring);
        parts.Add(Grow(title));
        parts.Add(star);
        var head = new El(Tag.Div, [.. parts]).Class("line").Set(Attr.Data("none"), PlainText.Of(m.Texts, "foldrow.add"));
        if (i is not null) return head.Set(Attr.Data("rest"), "");      // opened to be read: no field takes the cursor
        // what the marks of the words need: the areas, labels and people a line may name
        var words = JsonSerializer.Serialize(new
        {
            a = m.Areas.Select(x => new { n = x.Name, h = x.Household }),
            l = m.Labels.Select(x => x.Name),
            p = m.People.Select(x => x.Name),
        });
        return head.Set(Attr.Data("words"), words);
    }

    /// <summary>The ring: ticks the task (a project: its next step), or takes the tick of a done one back. Its form stands outside the window's own.</summary>
    private static IComponent? Ring(TaskModel m, string back, List<IComponent> after)
    {
        var v = m.Item!;
        var item = v.Item;
        var open = item.State == "open";
        var next = v.Lines.FirstOrDefault(x => x.State != "done");
        if (open && (item.Holds != "project" || next is not null))
        {
            var target = item.Holds == "project" ? next!.Id : item.Id;
            after.Add(new Form("/items/" + target.ToString("D") + "/done", new HiddenField("cid", Guid.CreateVersion7().ToString("D")), new HiddenField("next", item.Holds == "project" ? m.From : back)) { Id = DoneId, Layout = "" });
            return new Button("bulk.done", ButtonKind.Quiet) { FormId = DoneId, IconName = "circle", IconOnly = true };
        }
        if (open || v.History.FirstOrDefault(k => k.ItemId == item.Id) is not { } done) return null;
        after.Add(new Form("/completions/" + done.Id.ToString("D") + "/remove", new HiddenField("next", back)) { Id = DoneId, Layout = "" });
        return new Button("win.reopen", ButtonKind.Quiet) { FormId = DoneId, IconName = Ic.CheckCircle, IconOnly = true };
    }

    /// <summary>"⋯" of a task that exists: today, put away, the history, done earlier, delete.</summary>
    private static Menu? Menu(TaskModel m, string back, List<IComponent> after)
    {
        if (m.Item is not { } v) return null;
        var item = v.Item;
        var id = item.Id.ToString("D");
        var step = v.Parent is not null;
        var open = item.State == "open";
        List<MenuItem> lines = [];
        if (m.CanWrite && open && !step && v.LateDays > 0 && item.Rule is null)
        {
            after.Add(new Form("/items/bulk/move", new HiddenField("id", id), new HiddenField("day", Days.Text(m.Today)), new HiddenField("next", back)) { Id = TodayId, Layout = "" });
            lines.Add(MenuItem.Submit("win.today", "menu", "today", Ic.Sun, TodayId));
        }
        if (m.CanWrite && open && !step && (item.Household || v.Mine))
        {
            after.Add(new Form("/items/" + id + "/archive", new HiddenField("next", back)) { Id = AwayId, Layout = "" });
            lines.Add(MenuItem.Submit("win.archive", "menu", "archive", "archive", AwayId));
        }
        if (m.CanWrite && open && !step && (item.Household || v.Mine))
        {
            // back to the board the window stands over, with this card marked
            var board = m.From.Split('?')[0] is "/" or "/areas" or "/persons" ? m.From : "/";
            lines.Add(MenuItem.Link("marks.start", board + (board.Contains('?') ? "&" : "?") + "mark=" + id + "#item-" + id, Ic.CheckCircle));
        }
        if (!step) lines.Add(MenuItem.Link("item.history", "/items/" + id + "/history?from=" + Uri.EscapeDataString(m.From), Ic.History, dialog: true));
        if (m.CanWrite && open && !step && item.Rule is not null) lines.Add(MenuItem.Link("item.done_earlier", "/items/" + id + "/later", Ic.Clock, dialog: true));
        if (m.CanWrite)
        {
            // into the bin without a version (a change in the window raises it), with the list's Undo
            Form? gone = null;
            if (v.Parent is { } under) gone = new Form("/items/" + under.ToString("D") + "/lines", new HiddenField("do", "delete"), new HiddenField("line", id), new HiddenField("next", m.From)) { Id = DeleteId, Layout = "" };
            else if (item.Household || v.Mine) gone = new Form("/items/bulk", new HiddenField("do", "delete"), new HiddenField("id", id), new HiddenField("next", m.From)) { Id = DeleteId, Layout = "" };
            if (gone is not null) { after.Add(gone); lines.Add(MenuItem.Submit("common.delete", "menu", "delete", Ic.Trash, DeleteId, danger: true)); }
        }
        return lines.Count == 0 ? null : new Menu("win.menu", [.. lines]);
    }

    /// <summary>The six facts in their order, each a row that opens its choice where it stands.</summary>
    private static (List<IComponent> First, List<IComponent> Second) Rows(TaskModel m, FormState state)
    {
        var v = m.Item;
        var i = v?.Item;
        var due = Days.Parse(state.Value("due", (i is null ? m.Day : v!.Due ?? i.DueOn) is { } dd ? Days.Text(dd) : ""));
        var time = state.Value("time", i?.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "");
        var rule = i?.Rule;
        var preset = rule is null ? "once" : rule.Kind == "every" && Presets.Contains(rule.N.ToString(CultureInfo.InvariantCulture) + "-" + rule.Unit) ? rule.N.ToString(CultureInfo.InvariantCulture) + "-" + rule.Unit : "own";
        var own = preset == "own" ? rule! : null;
        var unit = own is null ? "week" : own.Kind == "weekdays" ? "week" : own.Unit;
        var days = state.Entered ? [.. state.Values("wd").Select(x => int.TryParse(x, out var n) ? n : 0)] : Enumerable.Range(1, 7).Where(d => own is { Kind: "weekdays" } && (own.Days & (1 << (d - 1))) != 0).ToArray();

        var first = new List<IComponent>
        {
            new FoldRow("items.col.due", new CalendarPick("due", due, "items.col.due") { Id = "due" })
            { Icon = Ic.Calendar, Value = due is { } day ? DayWords(m, day) : null, State = state, Names = ["due"], Open = m.Open == "due" },
            new FoldRow("items.col.time", new FormControl("time", "items.col.time", state, ControlKind.Time, start: i?.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "").Dial())
            { Icon = Ic.Clock, Value = time, State = state, Names = ["time"], Open = m.Open == "time" },
            new FoldRow("win.f.repeat",
                new ChoiceTiles("repeat", "win.f.repeat", state, Rhythms, preset),
                new ShownWhen(state, "repeat", ["own"],
                    new El(Tag.Div,
                        new FormControl("n", "win.every", state, ControlKind.Number, start: (own?.N ?? 3).ToString(CultureInfo.InvariantCulture)).Range("1", "365"),
                        new FormSelect("unit", "form.unit", state, Units, unit)).Class("line"),
                    new ShownWhen(state, "unit", ["week"], new WeekdayChips("wd", "win.on_days", days) { State = state }),
                    new FormSegmented("from", "win.from", state, Froms, own?.Kind == "after" ? "after" : "every")))
            { Icon = Ic.Refresh, Value = rule is null ? null : Bits.RuleWords(m.Texts, rule), State = state, Names = ["repeat", "n", "unit"], Open = m.Open == "repeat" },
        };

        var second = new List<IComponent>();
        var foreign = Foreign(v);
        if (!foreign)
        {
            var area = Guid.TryParse(state.Value("area", (i is null ? m.Area : v!.AreaId)?.ToString("D") ?? ""), out var chosen) ? chosen : (Guid?)null;
            var rows = m.Areas.Select(a => new PickRow(a.Id.ToString("D"), a.Name) { Colour = a.Color ?? -1, Icon = a.Icon }).ToList();
            List<IComponent> fields = [new PickList("area", rows) { Value = area?.ToString("D"), NoneKey = "form.no_area", Submits = false, TitleKey = "items.col.area" }];
            if (m.MayAreas) fields.Add(new FormControl("newarea", "win.new_area", state, maxLength: TaskInput.AreaNameMax).LabelHidden("win.new_area").Hints("off"));
            second.Add(new FoldRow("items.col.area", [.. fields])
            { Icon = Ic.Folder, Value = m.Areas.FirstOrDefault(a => a.Id == area)?.Name, Live = true, State = state, Names = ["area", "newarea"], Open = m.Open == "area" });
        }
        second.Add(Who(m, state));
        var ticked = state.Entered ? [.. state.Values("labels").Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty)] : v?.Labels?.Select(l => l.LabelId).ToArray() ?? [];
        List<IComponent> labels = [];
        if (m.Labels.Length > 0) labels.Add(new CheckChips("labels", "form.labels", [.. m.Labels.Select(l => new CheckChip(l.Id.ToString("D"), l.Name) { Cat = l.Colour })], [.. ticked.Select(x => x.ToString("D"))]) { State = state });
        if (m.MayAreas) labels.Add(new FormControl("newlabel", "win.new_label", state, maxLength: SaveLabel.NameMax).LabelHidden("win.new_label").Hints("off"));
        var names = string.Join(", ", m.Labels.Where(l => ticked.Contains(l.Id)).Select(l => l.Name));
        second.Add(new FoldRow("form.labels", [.. labels]) { Icon = Ic.Bookmark, Value = names, Live = true, State = state, Names = ["labels", "newlabel"], Open = m.Open == "labels" });
        return (first, second);
    }

    /// <summary>"Für": the household, me, one person or in turns; with it whom a private task is shared with and who takes turns.</summary>
    private static IComponent Who(TaskModel m, FormState state)
    {
        var v = m.Item;
        var i = v?.Item;
        if (Foreign(v))
        {
            // the owner's private item: a person it is shared with only gives it to somebody who has it
            var given = new List<Choice> { new("", "form.assignee.nobody") };
            foreach (var p in m.People) given.Add(new Choice(p.Id.ToString("D"), "form.person_name", null, p.Name));
            var to = state.Value("assignee", i!.AssigneeId?.ToString("D") ?? "");
            return new FoldRow("items.col.whose", new FormSelect("assignee", "items.col.whose", state, [.. given], to) { Dropdown = true })
            { Icon = Ic.User, Value = m.People.FirstOrDefault(p => p.Id.ToString("D") == to)?.Name, Live = true, State = state, Names = ["who"] };
        }
        var privateItem = i is not null && !i.Household;
        var rotaNow = v?.Rota ?? [];
        var choices = new List<Choice> { new(ForWhom.HouseholdValue, "form.household"), new(ForWhom.MineValue, "form.who.me") };
        var turns = new List<CheckRow>();
        var others = new List<CheckRow>();
        foreach (var p in m.People)
        {
            var id = p.Id.ToString("D");
            var shared = v is not null && Array.Exists(v.Shared, x => x.Id == p.Id);
            if (p.Id != m.Me) others.Add(new CheckRow(id, null, shared, p.Name));
            if (privateItem && p.Id != m.Me && !shared) continue;      // a private item is given only to its owner and the people it is shared with
            turns.Add(new CheckRow(id, null, rotaNow.Length == 0 || Array.Exists(rotaNow, x => x.User == p.Id), p.Name));
            choices.Add(new Choice(privateItem ? ForWhom.MinePersonPrefix + id : id, "form.person_name", null, p.Name));
        }
        if (turns.Count > 1) choices.Add(new Choice(privateItem ? ForWhom.MineRotaValue : ForWhom.RotaValue, "form.who.rota"));
        var start = i is null ? m.Who : ForWhom.Start(i.Household, i.AssigneeId, i.Rotates);
        var now = state.Value("who", start);
        var chosen = choices.FirstOrDefault(c => c.Value == now);
        List<IComponent> fields = [new FormSelect("who", "items.col.whose", state, [.. choices], start) { Dropdown = true }];
        if (turns.Count > 1) fields.Add(new ShownWhen(state, "who", [privateItem ? ForWhom.MineRotaValue : ForWhom.RotaValue], new CheckList("rota", "form.rota", state, [.. turns]), new InfoTip("rota-tip", "form.rota_hint")));
        if (others.Count > 0) fields.Add(new ShownWhen(state, "who", [ForWhom.MineValue], new CheckList("share", "form.share", state, [.. others]), new HiddenField("shared", "1")));
        var words = chosen.Value is null ? null : chosen.Text ?? PlainText.Of(m.Texts, chosen.TextKey);
        return new FoldRow("items.col.whose", [.. fields]) { Icon = Ic.User, Value = words, Live = true, State = state, Names = ["who", "share", "rota"], Open = m.Open == "who" };
    }

    /// <summary>
    /// The steps: the ones there are, with their ring (and, when there is more than one, the keys that move and drop them), and at the end one line that is the field for the next (Enter opens another). A checklist and a project show
    /// them under "Schritte"; a task folds them behind one quiet line.
    /// </summary>
    private static List<IComponent> Steps(TaskModel m, FormState state)
    {
        var v = m.Item;
        var kind = v is null ? m.Kind : KindOf(v.Item);
        List<IComponent> listed = [TaskSheet.Heading("lines.steps")];
        if (v is { Lines.Length: > 0 })
        {
            var project = v.Item.Holds == "project";
            var several = v.Lines.Length > 1;
            listed.Add(new RowList(v.Lines.Select((l, k) =>
            {
                var id = l.Id.ToString("D");
                var done = l.State == "done";
                var tick = new Button(done ? "row.untick" : "row.tick", ButtonKind.Quiet)
                { IconName = done ? Ic.CheckCircle : "circle", IconOnly = true, Name = "act", Value = (project ? done ? "unstep" : "step" : done ? "untick" : "tick") + ":" + id, Words = [("title", l.Title)] };
                List<IComponent> keys = [];
                if (project && several && k > 0) keys.Add(Act("lines.up", Ic.Up, "up:" + id));
                if (project && several && k < v.Lines.Length - 1) keys.Add(Act("lines.down", Ic.Down, "down:" + id));
                if (several) keys.Add(Act("lines.remove", Ic.X, "drop:" + id));
                return new Base.Ui.ListRow(tick, done ? new Muted(new Text(l.Title)) : new Text(l.Title), null, [.. keys]);
            })));
        }
        listed.Add(NewSteps("s", state));
        var parts = new List<IComponent> { new ShownWhen(state, "kind", ["list", "project"], [.. listed]) };
        if (kind == "task" && v is not { Lines.Length: > 0 })
            parts.Add(new ShownWhen(state, "kind", ["task"], new FoldCard("win.steps_add", NewSteps("t", state)) { Quiet = true, Open = state.Entered && state.Value("t0").Length > 0 }));
        return parts;

        static Button Act(string key, string icon, string value) => new(key, ButtonKind.Quiet) { IconName = icon, IconOnly = true, Name = "act", Value = value };
    }

    // what was typed before a refused save, then one empty field
    private static IComponent NewSteps(string prefix, FormState state)
    {
        var fields = new List<IComponent>();
        var next = 0;
        for (var k = 0; state.Entered && k <= ReadItem.LineCap; k++)
            if (state.Value(StepName(prefix, k)).Trim().Length > 0) { fields.Add(Step(StepName(prefix, k))); next = k + 1; }
        fields.Add(Step(StepName(prefix, next)));
        return new El(Tag.Div, [.. fields]).Class("stack").Set(Attr.Data("steps"), prefix);

        FormControl Step(string name) => new FormControl(name, "win.new_step", state, maxLength: 200).LabelHidden("win.new_step").Hints("off");
    }

    /// <summary>"Mehr": what the calendar plans with, the reminder, and the AI's helps.</summary>
    private static IComponent More(TaskModel m, FormState state)
    {
        var v = m.Item;
        var i = v?.Item;
        var p = v?.Planning;
        var parts = new List<IComponent>
        {
            new FormControl("minutes", "form.minutes", state, ControlKind.Number, start: i?.Minutes?.ToString(CultureInfo.InvariantCulture) ?? "").Range("1", "600"),
            new FormSegmented("priority", "form.priority", state, Priorities, p?.Priority == 3 ? "3" : "2"),
            new FormControl("min_part", "form.min_part", state, ControlKind.Number, start: p?.MinPart?.ToString(CultureInfo.InvariantCulture) ?? "").Range("1", "600"),
            new FormControl("not_before", "form.not_before", state, ControlKind.Date, start: p?.NotBefore is { } early ? Days.Text(early) : ""),
            Tip.Beside(new FormSwitch("splittable", "form.splittable", state, p?.Splittable ?? false), "splittable-tip", "form.splittable_hint"),
            Tip.Beside(new FormSwitch("no_reminder", "form.no_reminder", state, p?.NoReminder ?? false), "no-reminder-tip", "form.no_reminder_hint"),
        };
        // opened from "Aufräumen" (its cards have no key of their own for it) the way to the steps stands even while the AI is not there
        var tidy = m.From.StartsWith("/tidy?", StringComparison.Ordinal);
        if (v is not null && i!.State == "open" && (m.Ai || m.AiOff || tidy))
        {
            var at = "/items/" + i.Id.ToString("D");
            var from = tidy ? "?from=" + Uri.EscapeDataString(m.From) : "";
            if (i.Rule is null && i.Holds != "checklist") parts.Add(new LinkButton(at + "/steps-ai" + from, "tai.steps.link", ButtonKind.Tonal) { IconName = Ic.Spark, Dialog = true });
            if (v.AreaId is null || i.Minutes is null) parts.Add(new LinkButton(at + "/fill-ai" + from, "tai.fill.link", ButtonKind.Tonal) { IconName = Ic.Spark, Dialog = true });
        }
        var wrong = new[] { "minutes", "priority", "min_part", "not_before" }.Any(n => state.Error(n) is not null);
        return new FoldCard("form.more", [.. parts]) { Quiet = true, Open = wrong || m.Open == "more" };
    }

    /// <summary>The rows of somebody who may only read (or of a step): the same facts, nothing opens.</summary>
    private static List<IComponent> Fixed(TaskModel m)
    {
        var v = m.Item!;
        var i = v.Item;
        static FoldRow Row(string key, string icon, string? value) => new(key) { Icon = icon, Value = value, Fixed = true, EmptyKey = "win.none" };
        var who = v.Rota.Length > 0 ? string.Join(", ", v.Rota.Select(x => x.Name)) : i.AssigneeName ?? (i.Household ? PlainText.Of(m.Texts, "row.household") : m.People.FirstOrDefault(p => p.Id == v.Owner)?.Name);
        return
        [
            Row("items.col.due", Ic.Calendar, (v.Due ?? i.DueOn) is { } d ? DayWords(m, d) : null),
            Row("items.col.time", Ic.Clock, i.Time?.ToString("HH:mm", CultureInfo.InvariantCulture)),
            Row("win.f.repeat", Ic.Refresh, i.Rule is null ? null : Bits.RuleWords(m.Texts, i.Rule)),
            Row("items.col.area", Ic.Folder, i.AreaName),
            Row("items.col.whose", Ic.User, who),
            Row("form.labels", Ic.Bookmark, v.Labels is { Length: > 0 } ls ? string.Join(", ", ls.Select(x => x.Name)) : null),
        ];
    }

    /// <summary>"Heute, 24. Dez", "Montag, 28. Dez" within the week, then the date as a list writes it.</summary>
    private static string DayWords(TaskModel m, DateOnly d)
    {
        var date = Bits.Day(m.Texts.Format, d, m.Today);
        var n = d.DayNumber - m.Today.DayNumber;
        if (n is < -1 or > 6) return date;
        var name = n switch { -1 => "fmt.yesterday", 0 => "fmt.today", 1 => "fmt.tomorrow", _ => "fmt.weekday_long." + (((int)d.DayOfWeek + 6) % 7 + 1).ToString(CultureInfo.InvariantCulture) };
        var comma = date.IndexOf(", ", StringComparison.Ordinal);
        return PlainText.Of(m.Texts, name) + ", " + (comma < 0 ? date : date[(comma + 2)..]);
    }

    private sealed class TaskScript : IComponent
    {
        public void Write(ref Html h) => h.Use("p/TaskForm.js");
    }
}
