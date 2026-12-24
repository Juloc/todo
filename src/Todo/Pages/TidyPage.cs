using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Todo.Components;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// The window "Aufräumen" (<c>/tidy?from=&amp;way=age|one&amp;run=&amp;act=</c>): the overdue tasks by age with one choice for each block, or one task at a time with four keys. Opened from the list's row as a sheet over it; without script a page.
/// A post answers with the window again, so it stays open. The run travels in the address and so does the number of the next act, so the same post twice changes nothing twice; the server decides again what is overdue (<see cref="ApplyTidy"/>).
/// One by one the page keeps in hidden fields what was passed over and where each act stood ("Zurück").
/// </summary>
// PERF-04: up to 500 rows with their boxes. PERF-02: an act (one call), the person's way (one), the list and, one by one, the note of the task shown (two)
[Budget(Kb = 900, Calls = 5, Trips = 12)]
[Page("/tidy", "items.write", MaxBody = 131072)]
public sealed class TidyPage(ReadTidy read, ApplyTidy apply, UndoTidy undo, ReadPersonSettings settings, SaveSettings save, TextCatalog texts) : Page
{
    internal const string WayKey = "tidy_way";
    internal static readonly string[] Ways = ["age", "one"];
    private static readonly string[] Blocks = [TidyBlocks.Week, TidyBlocks.Month, TidyBlocks.Quarter, TidyBlocks.Older, TidyBlocks.Repeat];

    private string _from = "/", _way = "age";
    private Guid _run, _me;
    private int _act = 1;                                  // the number of the next act
    private TidyList _list = default!;
    private TidyItem? _current;                            // one by one: the task shown
    private List<Guid> _skip = [];                         // one by one: everything passed over, in order
    private int _start;                                    // one by one: where this round begins in _skip
    private List<(int Act, int Skipped, int Of, int Start)> _trail = [];     // one by one: each act and where the page stood then
    private int _of;                                       // one by one: how many this round began with
    private TidyApplied? _applied;
    private TidyUndone? _undone;
    private TextSet _texts = default!;

    public override async ValueTask Load(PageContext c)
    {
        Address(c);
        if (c.Query("way") is { } way && Ways.Contains(way)) _way = way;
        else
        {
            var stored = await c.Run(settings, new None());
            if (stored.Ok && stored.Value.TryGetValue(WayKey, out var json) && Ways.Contains(json.Trim('"'))) _way = json.Trim('"');
        }
        await LoadAsync(c);
    }

    private void Address(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        _texts = texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage);
        _from = Back.Path(c.Query("from"), "/");
        _run = Guid.TryParse(c.Query("run"), out var run) && run != Guid.Empty ? run : Guid.CreateVersion7();
        _act = int.TryParse(c.Query("act"), NumberStyles.None, CultureInfo.InvariantCulture, out var act) && act is > 0 and < 1_000_000 ? act : 1;
    }

    private async ValueTask LoadAsync(PageContext c)
    {
        var result = await c.Run(read, new TidyQuery());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        if (_way != "one" || _list.Items.Length == 0) return;
        var passed = Passed();
        var open = _list.Items.Count(i => !passed.Contains(i.Id));
        // only passed-over ones are left: a new round
        if (open == 0) { _start = _skip.Count; passed.Clear(); open = _list.Items.Length; _of = open; }
        _of = Math.Max(_of, open);
        var current = _list.Items.First(i => !passed.Contains(i.Id));
        var noted = await c.Run(read, new TidyQuery(current.Id));
        _current = noted.Ok ? noted.Value.Items.FirstOrDefault(i => i.Id == current.Id) ?? current : current;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Address(c);
        var way = c.Query("way");
        _way = way is not null && Ways.Contains(way) ? way : "age";
        ReadState(form);
        var act = form.Get("do");
        if (int.TryParse(c.Query("undo"), NumberStyles.None, CultureInfo.InvariantCulture, out var back))
        {
            var result = await c.Run(undo, new TidyUndoInput(_run, back));
            if (!result.Ok) return PageResult.From(result.Error!);
            _undone = result.Value;
        }
        else if (act == "back")
        {
            if (_trail.Count > 0)
            {
                var last = _trail[^1];
                var result = await c.Run(undo, new TidyUndoInput(_run, last.Act));
                if (!result.Ok) return PageResult.From(result.Error!);
                _trail.RemoveAt(_trail.Count - 1);
                if (_skip.Count > last.Skipped) _skip.RemoveRange(last.Skipped, _skip.Count - last.Skipped);
                _of = last.Of;
                _start = last.Start;
            }
        }
        else if (act == "skip")
        {
            if (Guid.TryParse(form.Get("id"), out var passed) && !Passed().Contains(passed) && _skip.Count < 2 * Tidy.Max) _skip.Add(passed);
        }
        else
        {
            var choices = act.Length > 0
                ? Guid.TryParse(form.Get("id"), out var one) && TidyInput.Whats.Contains(act) ? [new TidyChoice(one, act)] : []
                : Chosen(form);
            if (choices.Length > 0)
            {
                var result = await c.Run(apply, new TidyInput(_run, _act, choices));
                if (!result.Ok) return PageResult.From(result.Error!);
                _applied = result.Value;
                if (_way == "one" && _applied.Changed > 0) _trail.Add((_act, _skip.Count, _of, _start));
                _act++;
            }
        }
        // the way last used is the person's setting
        var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Text(WayKey, _way)]));
        if (!saved.Ok) return PageResult.From(saved.Error!);
        await LoadAsync(c);
        return PageResult.Render();
    }

    /// <summary>The choices of the blocks: the ticked tasks of every block that has one. What is no choice or no id is dropped.</summary>
    private static TidyChoice[] Chosen(FormData form)
    {
        var all = new List<TidyChoice>();
        foreach (var block in Blocks)
        {
            var what = form.Get("c-" + block);
            if (!TidyInput.Whats.Contains(what)) continue;
            foreach (var value in form.GetAll("t-" + block))
                if (Guid.TryParse(value.TrimStart('r'), out var id) && all.Count < Tidy.Max) all.Add(new TidyChoice(id, what));
        }
        return [.. all];
    }

    private void ReadState(FormData form)
    {
        _skip = [.. form.Get("skip").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Take(2 * Tidy.Max)];
        _start = int.TryParse(form.Get("start"), NumberStyles.None, CultureInfo.InvariantCulture, out var start) ? Math.Min(start, _skip.Count) : 0;
        _of = int.TryParse(form.Get("n"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Min(n, Tidy.Max) : 0;
        foreach (var part in form.Get("trail").Split(';', StringSplitOptions.RemoveEmptyEntries).TakeLast(Tidy.Max))
            if (part.Split('.') is [var a, var s, var o, var r] && int.TryParse(a, out var act) && int.TryParse(s, out var skipped) && int.TryParse(o, out var of) && int.TryParse(r, out var from) && act > 0 && skipped >= 0 && from >= 0)
                _trail.Add((act, skipped, of, from));
    }

    private HashSet<Guid> Passed() => [.. _skip.Skip(_start)];

    private string Here(string way) => "/tidy?from=" + Uri.EscapeDataString(_from) + "&way=" + way + "&run=" + _run.ToString("D") + "&act=" + N(_act);

    private string Words(string key, params (string Name, string Value)[] values) => PlainText.Of(_texts, key, values);

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public override void Define(PageBody page)
    {
        page.Title("tidy.title");
        var here = Here(_way);
        var last = _trail.Count > 0 ? _trail[^1].Act : _act - 1;
        List<IComponent> body = [new El(Tag.Span).Set(Attr.Data("rest"), "")];
        IComponent[] foot = [];
        IComponent? line = null;
        if (_list.Items.Length == 0)
        {
            body.Add(new EmptyState(Ic.CheckCircle, "tidy.all"));
            if (last > 0)
                body.Add(new Form(here + "&undo=" + N(last), new Button("common.undo", ButtonKind.Tonal) { IconName = "undo" }) { Layout = "stack center" });
            foot = [new LinkButton(_from, "tidy.finish", ButtonKind.Primary)];
        }
        else
        {
            if (Said(here) is { } said) body.Add(said);
            body.Add(new Capsule("tidy.ways",
                new NavLink(Here("age"), "tidy.w.age", _way == "age") { Dialog = true },
                new NavLink(Here("one"), "tidy.w.one", _way == "one") { Dialog = true }));
            if (_way == "one") body.Add(One(here));
            else
            {
                if (_list.Capped) body.Add(new El(Tag.P, new T("tidy.capped")));
                body.Add(new Form(here, ByAge()) { Id = "tidy", Layout = "stack s" });
                line = new El(Tag.Span).Set(Attr.Data("tidy-sum"), "")
                    .Set(Attr.Data("today"), Words("tidy.sum.today")).Set(Attr.Data("monday"), Words("tidy.sum.monday")).Set(Attr.Data("noday"), Words("tidy.sum.noday"))
                    .Set(Attr.Data("done"), Words("tidy.sum.done")).Set(Attr.Data("google"), Words("tidy.sum.google"))
                    .Set(Attr.Data("none"), Words("tidy.none_chosen")).Set(Attr.Data("one"), Words("tidy.change_one")).Set(Attr.Data("many"), Words("tidy.change_n"));
                foot = [new Button("tidy.change", ButtonKind.Primary) { FormId = "tidy" }];
            }
        }
        page.AddDialog(new DialogCard("tidy.title", _from, [new El(Tag.Div, [.. body]).Class("stack")], [], foot) { AsSheet = true, FootLine = line });
        page.Add(new TidyFiles());
    }

    /// <summary>The line of what the last post did: how many changed, with "Rückgängig" for that act, and what was left alone; or how many went back.</summary>
    private IComponent? Said(string here)
    {
        if (_undone is { } back)
            return new Toast(new Text(back.Left > 0 ? Words("tidy.undone_left", ("n", N(back.Undone)), ("left", N(back.Left))) : Words("tidy.undone", ("n", N(back.Undone)))));
        if (_applied is not { } done) return null;
        var left = done.LeftAlone == 0 ? null : done.LeftAlone == 1 ? Words("tidy.left_one") : Words("tidy.left", ("n", N(done.LeftAlone)));
        // one by one "Zurück" takes an act back; the line says only what was left alone
        if (_way == "one") return left is null ? null : new Toast(new Text(left)) { Tone = "" };
        var action = done.Changed > 0 ? new HintAction(here + "&undo=" + N(done.Act), "common.undo", Post: true) : (HintAction?)null;
        return new Toast(new Say("tidy.changed", ("n", N(done.Changed))), action) { Detail = left };
    }

    private IComponent[] ByAge()
    {
        var blocks = new List<IComponent>();
        foreach (var block in Blocks)
        {
            var items = _list.Items.Where(i => i.Block == block).ToArray();
            if (items.Length == 0) continue;
            List<Choice> choices = [new("today", "tidy.c.today", Ic.CheckCircle), new("monday", "tidy.c.monday", Ic.Calendar)];
            if (block != TidyBlocks.Repeat) choices.Add(new("noday", "tidy.c.noday", Ic.X));
            choices.Add(new("done", "tidy.c.done", Ic.Check));
            // the value says whether a row repeats (the script: it keeps a day)
            var rows = items.Select(i => new CheckRow((i.Repeats ? "r" : "") + i.Id.ToString("D"), null, true, i.Title, Sub(i))).ToArray();
            var title = "tidy.b." + block;
            var card = new FoldCard(title, new CheckList("t-" + block, title, FormState.Empty, rows))
            {
                Values = new Text(N(items.Length)),
                Under = new FormSegmented("c-" + block, title, FormState.Empty, [.. choices]) { NoneKey = "tidy.none" },
            };
            var box = new El(Tag.Div, card).Set(Attr.Data("tidy-block"), block);
            var google = string.Join(' ', items.Where(i => i.Google).Select(i => i.Id.ToString("D")));
            if (google.Length > 0) box.Set(Attr.Data("tidy-google"), google);
            blocks.Add(box);
        }
        return [.. blocks];
    }

    private string Day(DateOnly day)
    {
        Span<char> b = stackalloc char[Format.BufferSize];
        return new string(b[..Format.Column(b, day, _texts.Format)]);
    }

    private string Sub(TidyItem i)
    {
        List<string> parts = [Day(i.Day)];
        if (i.AreaName is { } area) parts.Add(area);
        if (i.Google) parts.Add("Google");
        if (i.PersonId is { } person && person != _me && i.PersonName is { } name) parts.Add(name);
        return string.Join(" · ", parts);
    }

    private IComponent One(string here)
    {
        var t = _current!;
        var passed = Passed();
        var at = Math.Clamp(_of - _list.Items.Count(i => !passed.Contains(i.Id)) + 1, 1, Math.Max(1, _of));
        List<string> facts = [Since(t.LateDays)];
        if (t.AreaName is { } area) facts.Add(area);
        if (t.PersonName is { } person) facts.Add(person);
        if (t.Rule is { } rule) facts.Add(Bits.RuleWords(_texts, rule));
        if (t.Google) facts.Add("Google");
        // each key in a box that grows: two share a line
        static El Key(string what, string label, string icon) => new El(Tag.Div, new Button(label, ButtonKind.Tonal) { Name = "do", Value = what, IconName = icon, Wide = true }).Class("grow");
        var lower = new El(Tag.Div).Class("line");
        if (!t.Repeats) lower.Add(Key("noday", "tidy.c.noday", Ic.X));
        lower.Add(Key("done", "tidy.c.done", Ic.Check));
        return new Form(here,
            new HiddenField("id", t.Id.ToString("D")),
            new HiddenField("skip", string.Join(',', _skip.Select(g => g.ToString("D")))),
            new HiddenField("n", N(_of)),
            new HiddenField("start", N(_start)),
            new HiddenField("trail", string.Join(';', _trail.Select(x => N(x.Act) + "." + N(x.Skipped) + "." + N(x.Of) + "." + N(x.Start)))),
            new El(Tag.Div,
                new El(Tag.H2, new Text(t.Title)),
                new El(Tag.P, new Text(string.Join(" · ", facts))),
                new El(Tag.P, new Text(t.Note ?? ""))).Class("stack").Class("s"),
            new El(Tag.Div, new El(Tag.Span, new Say("tidy.at", ("at", N(at)), ("of", N(_of)))), new Meter(at, _of) { Bare = true, LabelKey = "tidy.progress" }).Class("stack").Class("s"),
            new El(Tag.Div, Key("today", "tidy.c.today", Ic.CheckCircle), Key("monday", "tidy.c.monday", Ic.Calendar)).Class("line"),
            lower,
            new El(Tag.Div,
                new Button("tidy.skip", ButtonKind.Quiet) { Name = "do", Value = "skip" },
                new Button("tidy.back", ButtonKind.Quiet) { Name = "do", Value = "back", Disabled = _trail.Count == 0 }).Class("line").Class("between"))
        { Layout = "stack" };
    }

    private string Since(int days) => days switch
    {
        1 => Words("tidy.since.yesterday"),
        < 14 => Words("tidy.since.days", ("n", N(days))),
        < 60 => Words("tidy.since.weeks", ("n", N(days / 7))),
        _ => Words("tidy.since.months", ("n", N(days / 30))),
    };
}
