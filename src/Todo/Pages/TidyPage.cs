using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// The window "Aufräumen" (<c>/tidy?from=&amp;way=age|one|ai&amp;run=&amp;act=</c>): the overdue tasks by age with one choice for each block, one task at a time with four keys, or grouped as the AI proposes, each block with that choice set (only when the person can use the AI). Opened from the list's row as a sheet over it; without script a page.
/// A post answers with the window again, so it stays open. The run travels in the address and so does the number of the next act, so the same post twice changes nothing twice; the server decides again what is overdue (<see cref="ApplyTidy"/>).
/// The AI's way: each task shows what would happen and why, has its own choice (it wins over the block's, <see cref="Chosen"/>) and keys that lead to its edit window and its steps and back; what was chosen is kept with the run (<see cref="TidyProposals.Note"/>).
/// One by one the page keeps in hidden fields what was passed over and where each act stood ("Zurück").
/// </summary>
// PERF-04: up to 500 rows with their boxes, the AI's way each with its fields. PERF-02: an act (one call), the person's way (one), the list and, one by one, the note of the task shown or, the AI's way, what it proposed (two)
[Budget(Kb = 2500, Calls = 5, Trips = 12)]
[Page("/tidy", "items.write", MaxBody = TidyPage.Body)]
public sealed class TidyPage(ReadTidy read, ApplyTidy apply, UndoTidy undo, ProposeTidy propose, IAiClient ai, TidyProposals kept, ReadAiState aiState, ReadPersonSettings settings, SaveSettings save, TextCatalog texts) : Page
{
    // 500 tasks with their fields, titles escaped
    internal const int Body = 2 * 1024 * 1024;
    internal const string WayKey = "tidy_way";
    internal static readonly string[] Ways = ["age", "one", "ai"];
    private static readonly string[] Blocks = [TidyBlocks.Week, TidyBlocks.Month, TidyBlocks.Quarter, TidyBlocks.Older, TidyBlocks.Repeat];
    // the groups of the AI's way, in the order shown; "unsure" sets no choice
    private static readonly string[] Proposals = ["today", "monday", "noday", "done", "unsure"];

    private string _from = "/", _way = "age";
    private Guid _run, _me;
    private bool _newAreas;                                // the person may make an area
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
    private OutsideWay? _aiMissing;                        // JulOS is linked but not its AI: the way then says so
    private bool _canAsk, _off;                            // the AI can be used; it is set up but not switched on for this person (the way then holds the key that does)
    private TidyDraft? _draft;                             // the AI's way: what the person chose so far
    private Dictionary<Guid, TidyProposed>? _proposed;     // the AI's way: what was proposed in this run, or null
    private string? _failed;                               // the AI's way: the code of the ask that failed

    public override async ValueTask Load(PageContext c)
    {
        Address(c);
        if (c.Query("way") is { } way && Ways.Contains(way)) _way = way;
        else
        {
            var stored = await c.Run(settings, new None());
            if (stored.Ok && stored.Value.TryGetValue(WayKey, out var json) && Ways.Contains(json.Trim('"'))) _way = json.Trim('"');
        }
        await OfferAsync(c);
        await LoadAsync(c);
    }

    private void Address(PageContext c)
    {
        _me = c.Caller?.UserId ?? Guid.Empty;
        _newAreas = c.Allows("areas.write");
        _texts = texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage);
        _from = Back.Path(c.Query("from"), "/");
        _run = Guid.TryParse(c.Query("run"), out var run) && run != Guid.Empty ? run : Guid.CreateVersion7();
        _act = int.TryParse(c.Query("act"), NumberStyles.None, CultureInfo.InvariantCulture, out var act) && act is > 0 and < 1_000_000 ? act : 1;
    }

    /// <summary>Whether the AI can be used, or could be once the person switches it on or JulOS allows it; with no hub its way is not there and is the one by age.</summary>
    private async ValueTask OfferAsync(PageContext c)
    {
        _canAsk = await ai.AvailableAsync(_me, c.Ct);
        _off = !_canAsk && await ai.ConfiguredAsync(c.Ct);
        if (!_canAsk && !_off && await c.Run(aiState, new None()) is { Ok: true } state && state.Value.Way is { Kind: OutsideWayKind.NeedsHubRight } way) _aiMissing = way;
        if (_way == "ai" && !_canAsk && !_off && _aiMissing is null) _way = "age";
    }

    private async ValueTask LoadAsync(PageContext c)
    {
        var result = await c.Run(read, new TidyQuery());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
        if (_way == "ai" && _canAsk && _proposed is null && _list.Items.Length > 0)
        {
            var kept = await c.Run(propose, new TidyProposalInput(false, _texts.Language));
            if (kept.Ok) Take(kept.Value);
        }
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

    private void Take(TidyProposal proposal) => (_proposed, _draft) = (proposal.Items?.ToDictionary(p => p.Item), proposal.Draft);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Address(c);
        var way = c.Query("way");
        _way = way is not null && Ways.Contains(way) ? way : "age";
        await OfferAsync(c);
        ReadState(form);
        var act = form.Get("do");
        if (_way == "ai" && Draft(form) is { } draft)
        {
            // "Zurück zum Vorschlag" drops what the person did with a card; "Zurück zum Original" takes the suggestion off it
            if (form.Get("reset").Split('.') is [var back0, var of0] && Guid.TryParse(of0, out var card))
            {
                if (back0 == "ai") draft.Choices.Remove(card);
                else if (back0 == "orig") draft.Choices[card] = new TidyPick("keep", true, true);
            }
            await kept.NoteAsync(_me, draft, c.Ct);
        }
        // "Ändern" and "Unterpunkte" of a task: its window, which leads back here
        if (form.Get("go").Split('.') is [var page, var to] && page is "edit" or "steps-ai" && Guid.TryParse(to, out var item))
            return PageResult.Redirect("/items/" + item.ToString("D") + "/" + (page == "edit" ? "window" : page) + "?from=" + Uri.EscapeDataString(Here("ai")));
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
        // a mark's × without script: the draft above was read without that field
        else if (form.Get("reset").Length > 0) { }
        else if (act is "ask" or "on")
        {
            // "KI einschalten" sets the person's own switch and asks at once
            if (act == "on" && _way == "ai" && _off)
            {
                if (await AiBits.SwitchOnAsync(c, save) is { } error) _failed = error.Code;
                else (_canAsk, _off) = (true, false);
            }
            if (_way == "ai" && _canAsk)
            {
                var result = await c.Run(propose, new TidyProposalInput(true, _texts.Language));
                if (result.Ok) Take(result.Value);
                else _failed = result.Error!.Code;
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

    private static bool Choosable(string what) => TidyInput.Whats.Contains(what);

    /// <summary>The rows of one block of the AI's way as posted: the task and the choice its field showed beforehand (<c>p-&lt;block&gt;</c> holds <c>id.choice</c>).</summary>
    private static IEnumerable<(Guid Id, string Proposed)> Rows(FormData form, string block)
    {
        foreach (var value in form.GetAll("p-" + block))
            if (value.Split('.') is [var id, var proposed] && Guid.TryParse(id, out var item) && Choosable(proposed)) yield return (item, proposed);
    }

    private static HashSet<Guid> Ticked(FormData form, string block) =>
        [.. form.GetAll("t-" + block).Select(v => Guid.TryParse(v.TrimStart('r'), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty)];

    /// <summary>
    /// What the fields of one card changed, against what they showed (<c>e-t0-</c>, <c>e-a0-</c>, <c>e-r0-</c>); null: nothing. A mark's × (<c>reset</c> = <c>field.id</c>) takes its field out.
    /// </summary>
    private static TidyEdit? Edited(FormData form, Guid item)
    {
        var id = item.ToString("D");
        var reset = form.Get("reset");
        string? Field(string f)
        {
            var now = form.Get("e-" + f + "-" + id).Trim();
            return reset != f + "." + id && now != form.Get("e-" + f + "0-" + id).Trim() ? now : null;
        }
        var title = Field("t") is { Length: > 0 and <= 200 } t ? t : null;
        // a card without its rhythm's fields changes nothing of the repeat
        var said = form.Get("repeat-" + id).Length > 0 ? RhythmFields.Posted(form, "-" + id) : null;
        var repeat = said?.Text() is { } r && said.Rule() is not null == said.Repeats && reset != "r." + id && r != form.Get("e-r0-" + id) ? r : null;
        var area = Field("a");
        var name = area == "new" ? form.Get("e-n-" + id).Trim() : "";
        Guid? to = Guid.TryParse(area, out var a) ? a : null;
        var day = Field("d") is { Length: > 0 } d && DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on) ? on : (DateOnly?)null;
        var edit = new TidyEdit(title, area == "" || to is not null || name.Length is > 0 and <= 60, to, name.Length is > 0 and <= 60 ? name : null, repeat, day);
        return edit.Empty ? null : edit;
    }

    /// <summary>
    /// What a post changes. By age: the ticked tasks of every block that has a choice. The AI's way, task by task: only a ticked one changes; its own choice wins (<c>w-&lt;id&gt;</c>, when it differs from what was shown or
    /// <c>o-&lt;id&gt;</c> says the person set it); else the block's choice when the person changed it; else what was shown. What is no choice or no id is dropped.
    /// </summary>
    private static TidyChoice[] Chosen(FormData form)
    {
        var all = new List<TidyChoice>();
        void Take(Guid id, string what)
        {
            var edit = Edited(form, id);
            what = Shown(what, edit);
            if (Choosable(what) && all.Count < Tidy.Max) all.Add(new TidyChoice(id, what, edit));
        }
        foreach (var block in Blocks)
            foreach (var id in Ticked(form, block)) Take(id, form.Get("c-" + block));
        foreach (var proposal in Proposals)
        {
            var block = "ai-" + proposal;
            var group = form.Get("c-" + block);
            var rows = Rows(form, block).ToArray();
            var ticked = Ticked(form, block);
            // a post that names no rows: the block's choice for what is ticked
            if (rows.Length == 0) { foreach (var id in ticked) Take(id, group); continue; }
            var regrouped = group != (proposal == "unsure" ? "" : proposal);
            foreach (var (id, proposed) in rows)
            {
                if (!ticked.Contains(id)) continue;
                var own = form.Get("w-" + id.ToString("D"));
                if (Choosable(own) && (own != proposed || form.Get("o-" + id.ToString("D")) == "1")) Take(id, own);
                else Take(id, regrouped ? group : proposed);
            }
        }
        return [.. all];
    }

    /// <summary>The choice a card shows: a day of the person's own wins; "day" without one is no choice.</summary>
    private static string Shown(string what, TidyEdit? edit) => edit?.Day is not null ? "day" : what == "day" ? "" : what;

    /// <summary>What the form shows now, to show it again after the person was elsewhere; null when it is no form of the AI's way.</summary>
    internal static TidyDraft? Draft(FormData form)
    {
        var choices = new Dictionary<Guid, TidyPick>();
        var groups = new Dictionary<string, string>();
        foreach (var proposal in Proposals)
        {
            var block = "ai-" + proposal;
            var ticked = Ticked(form, block);
            var rows = 0;
            foreach (var (id, proposed) in Rows(form, block).Take(Tidy.Max))
            {
                var own = form.Get("w-" + id.ToString("D"));
                var edit = Edited(form, id);
                var what = Shown(Choosable(own) ? own : proposed, edit);
                choices[id] = new TidyPick(what.Length > 0 ? what : proposed, ticked.Contains(id), form.Get("o-" + id.ToString("D")) == "1" || edit?.Day is not null, edit);
                rows++;
            }
            if (rows > 0) groups[block] = form.Get("c-" + block) is var g && TidyInput.Whats.Contains(g) ? g : "";
        }
        return choices.Count > 0 ? new TidyDraft(choices, groups) : null;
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
            List<NavLink> ways = [new(Here("age"), "tidy.w.age", _way == "age") { Dialog = true }, new(Here("one"), "tidy.w.one", _way == "one") { Dialog = true }];
            if (_canAsk || _off || _aiMissing is not null) ways.Add(new NavLink(Here("ai"), "tidy.w.ai", _way == "ai") { Dialog = true });
            body.Add(new Capsule("tidy.ways", [.. ways]));
            if (_way == "ai" && _failed is { } code) body.Add(new El(Tag.P, new Text(Words(_texts.TryGet("err." + code, out _) ? "err." + code : "err.ai_failed"))));
            if (_way == "one") body.Add(One(here));
            else if (_way == "ai" && _aiMissing is not null) body.Add(new OutsideMissing(_aiMissing, AiLink.Name));
            else if (_way == "ai" && _off) body.Add(AiBits.TurnOn(here, "tidy.ai.sends", "do"));
            else if (_way == "ai" && _proposed is null)
                body.Add(new Form(here, new El(Tag.P, new T("tidy.ai.text")), new Button("tidy.ai.get", ButtonKind.Primary) { Name = "do", Value = "ask", IconName = Ic.Spark, Wide = true }) { Layout = "stack" });
            else
            {
                if (_list.Capped) body.Add(new El(Tag.P, new T("tidy.capped")));
                body.Add(new Form(here, _way == "ai" ? ByProposal() : InColumns(ByAge())) { Id = "tidy", Layout = "stack s" });
                if (_way == "ai")
                    body.Add(new Form(here, new Button("tidy.ai.again", ButtonKind.Quiet) { Name = "do", Value = "ask", IconName = Ic.Refresh }) { Layout = "stack center" });
                line = new El(Tag.Span).Set(Attr.Data("tidy-sum"), "")
                    .Set(Attr.Data("today"), Words("tidy.sum.today")).Set(Attr.Data("monday"), Words("tidy.sum.monday")).Set(Attr.Data("noday"), Words("tidy.sum.noday"))
                    .Set(Attr.Data("day"), Words("tidy.sum.day")).Set(Attr.Data("done"), Words("tidy.sum.done")).Set(Attr.Data("keep"), Words("tidy.sum.keep")).Set(Attr.Data("google"), Words("tidy.sum.google"))
                    .Set(Attr.Data("none"), Words("tidy.none_chosen")).Set(Attr.Data("one"), Words("tidy.change_one")).Set(Attr.Data("many"), Words("tidy.change_n"));
                foot = [new Button("tidy.change", ButtonKind.Primary) { FormId = "tidy" }];
            }
        }
        page.AddDialog(new DialogCard("tidy.title", _from, [new El(Tag.Div, [.. body]).Class("stack")], [], foot, _way == "one" ? 'm' : 'l') { AsSheet = true, FootLine = line });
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

    private IComponent[] ByAge() =>
        BlocksOf(Blocks.Select(block => (block, "tidy.b." + block, _list.Items.Where(i => i.Block == block).ToArray(), "",
            (Func<TidyItem[], IComponent>)(items => new CheckList("t-" + block, "tidy.b." + block, FormState.Empty,
                [.. items.Select(i => new CheckRow(Ticket(i), null, true, i.Title, Sub(i, Day(i.Day))))])))));

    /// <summary>
    /// Grouped by what was proposed: a head of one line with the group's own choice, then a card for each task. What the proposal does not know (also a task that became overdue since) is "unsure".
    /// From 900 px the cards of a group stand in two columns, so no half of the window is ever empty.
    /// </summary>
    private IComponent[] ByProposal()
    {
        TidyProposed Of(TidyItem i) => _proposed!.TryGetValue(i.Id, out var p) && !(p.What == "noday" && i.Repeats) ? p : new TidyProposed(i.Id, "unsure", "", p?.Edit);
        var groups = _list.Items.ToLookup(i => Of(i).What);
        var draft = _draft;
        List<IComponent> boxes = [];
        foreach (var what in Proposals)
        {
            var items = groups[what].ToArray();
            if (items.Length == 0) continue;
            var block = "ai-" + what;
            var chosen = draft?.Groups.TryGetValue(block, out var group) == true ? group : what == "unsure" ? "" : what;
            List<Choice> choices = what == "unsure" ? [new("", "tidy.every.pick")] : [];
            choices.Add(new("today", "tidy.every.today"));
            choices.Add(new("monday", "tidy.every.monday"));
            // a repeating one keeps a day
            if (items.Any(i => !i.Repeats)) choices.Add(new("noday", "tidy.every.noday"));
            choices.Add(new("done", "tidy.every.done"));
            var shown = new ReviewGroup(new T("tidy.p." + what), items.Length, new FormSelect("c-" + block, "tidy.every", FormState.Empty, [.. choices], chosen) { HideLabel = true },
                [.. items.Select(i => Proposed(i, what, Of(i), draft))]) { Note = what == "done" ? new T("tidy.guess") : null };
            boxes.Add(Block(block, items, shown));
        }
        return [.. boxes];
    }

    /// <summary>
    /// One task of the AI's way, a calm card: its box, its title (which folds open its fields: title, area, repeat, and the key to its edit window, the way back into this run) and its own small choice; under them a mark for each
    /// field that changes (its × takes that one back), its area and the AI's reason behind the spark. Unticked means it stays. What the AI takes for done is only proposed: the person ticks it (the AI guesses from the title).
    /// </summary>
    private ReviewCard Proposed(TidyItem i, string what, TidyProposed ai, TidyDraft? draft)
    {
        var id = i.Id.ToString("D");
        var proposed = what == "unsure" ? "today" : what;
        // until the person's choice is kept, the card holds what the AI filled in
        var (now, on, own, edit) = draft?.Choices.GetValueOrDefault(i.Id) ?? new TidyPick(proposed, what is not ("done" or "unsure"), false, ai.Edit);
        var reason = ai.Same ? Words("tidy.ai.same") : ai.Reason;
        if (now == "noday" && i.Repeats) now = proposed;
        var mine = own || now != proposed || edit != ai.Edit;
        List<Choice> choices = [new("today", "tidy.c.today"), new("monday", "tidy.c.monday")];
        if (!i.Repeats) choices.Add(new("noday", "tidy.c.noday"));
        choices.Add(new("day", "tidy.c.day"));
        choices.Add(new("done", "tidy.c.done"));
        choices.Add(new("keep", "tidy.c.keep"));
        List<ReviewFact> meta = [];
        if (i.AreaName is { } area) meta.Add(new(new Text(area), new CatMark(i.AreaIcon) { Size = CatMarkSize.Small }, Replaced: true));
        if (i.PersonId is { } person && person != _me && i.PersonName is { } name) meta.Add(new(new Text(name)));
        // once the person changed the card it is theirs: no sign of the AI, no reason of the AI
        if (mine) meta.Add(new(new Text(Words("tidy.mine")), new Icon(Ic.Edit), Reason: true));
        else if (reason.Length > 0) meta.Add(new(new Text(reason), new Icon(Ic.Spark), Reason: true));

        var title = edit?.Title ?? i.Title;
        List<IComponent> fields =
        [
            new HiddenField("e-t0-" + id, i.Title),
            new FormControl("e-t-" + id, "tidy.f.title", FormState.Empty, ControlKind.Text, 200, title),
        ];
        var picked0 = edit?.Day;
        fields.Add(new HiddenField("e-d0-" + id, ""));
        fields.Add(new FormControl("e-d-" + id, "tidy.f.day", FormState.Empty, ControlKind.Date, 10, picked0?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
        var marks = new List<ReviewMark>
        {
            Mark("t", id, edit?.Title is null ? "" : Words("tidy.m.was", ("x", Short(i.Title))), mine ? null : ai.Edit?.Title, edit?.Title, ("word", Words("tidy.m.was"))),
            Mark("d", id, picked0 is { } chosenDay ? Words("tidy.m.day", ("x", Day(chosenDay))) : "", null, null, ("word", Words("tidy.m.day"))),
        };
        // somebody else's private item is not filed by the person it is shared with
        if (!i.Foreign)
        {
            var areas = _list.Areas.Where(a => a.Household || !i.Household).ToArray();
            var shown = i.AreaId?.ToString("D") ?? "";
            var newName = edit is { AreaSet: true, NewArea: { } n } ? n : "";
            var picked = edit is not { AreaSet: true } ? shown : newName.Length > 0 && _newAreas ? "new" : edit.Area?.ToString("D") ?? "";
            List<Choice> to = [new("", "win.none"), .. areas.Select(a => new Choice(a.Id.ToString("D"), "", Text: a.Name))];
            if (_newAreas) to.Add(new("new", "tidy.f.new"));
            fields.Add(new HiddenField("e-a0-" + id, shown));
            fields.Add(new FormSelect("e-a-" + id, "tidy.f.area", FormState.Empty, [.. to], picked) { Search = false });
            if (_newAreas) fields.Add(new ReviewNew(new FormControl("e-n-" + id, "tidy.f.name", FormState.Empty, ControlKind.Text, 60, newName)));
            // before and after in one mark: "Garden → Home"; the old area is then not named a second time (ReviewMark.Replaces)
            string Word(string key) => i.AreaName is { } old ? Words("tidy.m.from_" + key).Replace("{from}", old, StringComparison.Ordinal) : Words("tidy.m." + key);
            var said = "";
            if (edit is { AreaSet: true })
            {
                var same = areas.FirstOrDefault(a => newName.Length > 0 ? string.Equals(a.Name, newName, StringComparison.CurrentCultureIgnoreCase) : a.Id == edit.Area);
                said = same is not null ? Word("list").Replace("{x}", same.Name, StringComparison.Ordinal) : newName.Length > 0 ? Word("new").Replace("{x}", newName, StringComparison.Ordinal) : Words("tidy.m.nolist");
            }
            static string? Code(TidyEdit? e) => e is not { AreaSet: true } ? null : e.NewArea is { } n ? "new:" + n : e.Area?.ToString("D") ?? "";
            marks.Add(Mark("a", id, said, mine ? null : Code(ai.Edit), Code(edit), ("word", Word("list")), ("new", Word("new")), ("none", Words("tidy.m.nolist"))) with { Replaces = true });
        }
        var rule = Rhythm.Of(i.Rule).Text();
        var now2 = RuleOf(edit?.Repeat) is var (set, to2) && set ? to2 : i.Rule;
        fields.Add(new HiddenField("e-r0-" + id, rule));
        fields.Add(new RhythmFields(_texts, FormState.New(), "-" + id, now2, edit?.Day ?? i.Day));
        fields.Add(new ReviewMore("tidy.back.ai", "reset", "ai." + id));
        fields.Add(new ReviewMore("tidy.back.orig", "reset", "orig." + id));
        fields.Add(new ReviewMore("tidy.more", "go", "edit." + id));
        marks.Add(Mark("r", id, RuleOf(edit?.Repeat) is var (changed, to3) && changed ? to3 is null ? Words("tidy.m.once") : RhythmWords.Capital(Bits.RuleWords(_texts, to3)) : "", mine ? null : ai.Edit?.Repeat, edit?.Repeat, ("once", Words("tidy.m.once"))));

        List<IComponent> hidden = [new HiddenField("p-ai-" + what, id + "." + proposed)];
        if (own) hidden.Add(new HiddenField("o-" + id, "1"));
        return new ReviewCard(new CheckList("t-ai-" + what, "tidy.b.pick", FormState.Empty, [new CheckRow(Ticket(i), null, on, i.Title)]), title,
            new FormSelect("w-" + id, "tidy.own", FormState.Empty, [.. choices], now) { HideLabel = true })
        {
            Hidden = hidden,
            Marks = marks,
            Facts = meta,
            Fields = fields,
            Data = [("tidy-task", proposed), ("mine", Words("tidy.mine"))],
        };
    }

    /// <summary>A title in one line of a phone.</summary>
    private static string Short(string title) => title.Length <= 24 ? title : title[..23].TrimEnd() + "…";

    /// <summary>The rule a repeat's short text stands for (<see cref="Rhythm.Line.Text"/>); Set is false without a text.</summary>
    private static (bool Set, Rule? Rule) RuleOf(string? text)
    {
        if (text is null || !ChangeFact.TryRepeat(text, out var n, out var unit, out var days)) return (false, null);
        if (text == "once") return (true, null);
        return (true, new Rule(unit == "week" && days != 0 ? "weekdays" : text.EndsWith(Rhythm.After, StringComparison.Ordinal) ? "after" : "every", n, unit, days));
    }

    /// <summary>
    /// One change of a card, there only while it changes something; the × takes it back (without script it posts the form). <paramref name="ai"/> is what the AI filled in: while the field still holds it, the spark says so.
    /// </summary>
    private ReviewMark Mark(string field, string id, string said, string? ai, string? now, params (string Name, string Value)[] data) =>
        new(field, said, new ReviewUndo("reset", field + "." + id, Words("tidy.reset")))
        {
            Spark = ai is not null,
            ByAi = ai is not null && ai == now,
            Data = ai is null ? data : [.. data, ("ai", ai)],
        };

    private static El Block(string block, TidyItem[] items, IComponent content)
    {
        var box = new El(Tag.Div, content).Set(Attr.Data("tidy-block"), block);
        var google = string.Join(' ', items.Where(i => i.Google).Select(i => i.Id.ToString("D")));
        if (google.Length > 0) box.Set(Attr.Data("tidy-google"), google);
        return box;
    }

    private static DialogCols Columns(IComponent[] blocks, int first) =>
        new([new El(Tag.Div, blocks[..first]).Class("stack s")], [new El(Tag.Div, blocks[first..]).Class("stack s")]) { LateColumns = true };

    // the value says whether a row repeats (the script: it keeps a day)
    private static string Ticket(TidyItem i) => (i.Repeats ? "r" : "") + i.Id.ToString("D");

    /// <summary>On a computer the blocks stand in two columns, so the window uses its width instead of its height; on a phone they stay under each other in their order.</summary>
    private static IComponent[] InColumns(IComponent[] blocks) => blocks.Length < 2 ? blocks : [Columns(blocks, (blocks.Length + 1) / 2)];

    /// <summary>One block by age: its name and number, the choice (<c>Chosen</c> sets one), and folded under it its tasks (<c>Body</c>). An empty block is not shown.</summary>
    private IComponent[] BlocksOf(IEnumerable<(string Block, string Title, TidyItem[] Items, string Chosen, Func<TidyItem[], IComponent> Body)> groups)
    {
        var blocks = new List<IComponent>();
        foreach (var (block, title, items, chosen, body) in groups)
        {
            if (items.Length == 0) continue;
            List<Choice> choices = [new("today", "tidy.c.today", Ic.CheckCircle), new("monday", "tidy.c.monday", Ic.Calendar)];
            // a repeating one keeps a day
            if (items.Any(i => !i.Repeats)) choices.Add(new("noday", "tidy.c.noday", Ic.X));
            choices.Add(new("done", "tidy.c.done", Ic.Check));
            var card = new FoldCard(title, body(items))
            {
                Values = new Text(N(items.Length)),
                Under = new FormSegmented("c-" + block, title, FormState.Empty, [.. choices], chosen) { NoneKey = "tidy.none" },
            };
            blocks.Add(Block(block, items, card));
        }
        return [.. blocks];
    }

    private string Day(DateOnly day)
    {
        return Bits.Day(_texts.Format, day, _list.Today);
    }

    private string Sub(TidyItem i, string first)
    {
        List<string> parts = first.Length > 0 ? [first] : [];
        if (i.AreaName is { } area) parts.Add(area);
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
        static Button Key(string what, string label, string icon) => new(label, ButtonKind.Tonal) { Name = "do", Value = what, IconName = icon };
        List<IComponent> keys = [Key("today", "tidy.c.today", Ic.CheckCircle), Key("monday", "tidy.c.monday", Ic.Calendar)];
        if (!t.Repeats) keys.Add(Key("noday", "tidy.c.noday", Ic.X));
        keys.Add(Key("done", "tidy.c.done", Ic.Check));
        return new Form(here,
            new HiddenField("id", t.Id.ToString("D")),
            new HiddenField("skip", string.Join(',', _skip.Select(g => g.ToString("D")))),
            new HiddenField("n", N(_of)),
            new HiddenField("start", N(_start)),
            new HiddenField("trail", string.Join(';', _trail.Select(x => N(x.Act) + "." + N(x.Skipped) + "." + N(x.Of) + "." + N(x.Start)))),
            new OneAtATime(t.Title, new Text(string.Join(" · ", facts)), keys)
            {
                Note = t.Note,
                At = new Say("tidy.at", ("at", N(at)), ("of", N(_of))),
                Meter = new Meter(at, _of) { Bare = true, LabelKey = "tidy.progress" },
                Under =
                [
                    new Button("tidy.skip", ButtonKind.Quiet) { Name = "do", Value = "skip" },
                    new Button("tidy.back", ButtonKind.Quiet) { Name = "do", Value = "back", Disabled = _trail.Count == 0 },
                ],
            })
        { Layout = "" };
    }

    private string Since(int days) => days switch
    {
        1 => Words("tidy.since.yesterday"),
        < 14 => Words("tidy.since.days", ("n", N(days))),
        < 60 => Words("tidy.since.weeks", ("n", N(days / 7))),
        _ => Words("tidy.since.months", ("n", N(days / 30))),
    };
}

/// <summary>What the person chose in the AI's way, kept as it is chosen (Tidy.js sends the form after each change): leaving or closing the window loses nothing.</summary>
[Page("/tidy/note", "items.write", PostOnly = true, MaxBody = TidyPage.Body)]
public sealed class TidyNotePage(TidyProposals kept) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (TidyPage.Draft(form) is { } draft) await kept.NoteAsync(c.Caller?.UserId ?? Guid.Empty, draft, c.Ct);
        return PageResult.Redirect("/tidy");
    }
}
