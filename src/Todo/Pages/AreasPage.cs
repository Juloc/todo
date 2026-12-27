using System.Globalization;
using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Logic;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// "Bereiche": a tile per area (mark, name, open tasks, how many of them are late); a press opens the list of that area, the pencil changes it. While several areas look alike and the AI is there, the key that asks it for symbols and colours.
/// </summary>
[Budget(Kb = 450, Calls = 4, Trips = 5)]
[Page("/areas", "items.read")]
public sealed class AreasPage(ReadBoard read, ReadAiChoice choice, TodoBadges badges) : Page
{
    private BoardView? _board;
    private bool _canWrite, _canAreas, _ai;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _canAreas = c.Allows("areas.write");
        var result = await c.Run(read, new BoardQuery());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _board = result.Value;
        badges.Set(c.Caller?.UserId ?? Guid.Empty, _board.Counts);
        _ai = _canAreas && Alike(_board.Areas) && await c.Run(choice, new None()) is { Ok: true, Value.Available: true };
    }

    /// <summary>At least three areas share a symbol or have no colour.</summary>
    internal static bool Alike(BoardArea[] areas) => areas.GroupBy(a => a.Icon).Any(g => g.Count() >= 3) || areas.Count(a => a.Color is null) >= 3;

    public override void Define(PageBody page)
    {
        var board = _board!;
        page.Title("nav.areas");
        if (_ai) page.Add(new Form("/areas/looks", new HiddenField("step", "ask"), new Button("looks.ask", ButtonKind.Tonal) { IconName = Ic.Spark, Wide = true }));
        if (board.Areas.Length == 0) page.Add(new EmptyState(Ic.Inbox, "areas.empty.title", "areas.empty.text"));
        else page.Add(new Tiles(board, _canAreas));
        var resting = board.Areas.Where(a => a.Resting).ToArray();
        if (resting.Length > 0) page.Add(new Resting(resting, _canAreas));
        if (_canAreas) page.Add(new LinkButton("/settings/areas/new", "areas.new", ButtonKind.Tonal) { IconName = Ic.Plus, Dialog = true });
        if (!_canWrite) return;
        page.Add(new QuickAdd("/areas", TodayPage.Words(board)));
        page.Add(new ActionBar(null, null, QuickAdd.Opener()) { Pill = true });
    }

    /// <summary>The resting areas, folded under the tiles: a press wakes one.</summary>
    private sealed class Resting(BoardArea[] areas, bool canAreas) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Details); h.Class("al-noday"u8);
            h.Open(Tag.Summary); new T("areas.rest").Write(ref h); h.Open(Tag.Span); h.Class("al-n"u8); h.Text(OneList.N(areas.Length)); h.Close(Tag.Span); h.Close(Tag.Summary);
            foreach (var a in areas)
            {
                var words = new El(Tag.Div, new AreaMark(a.Icon, a.Color), new El(Tag.Span, new Text(a.Name))).Class("cluster");
                if (canAreas) new Form("/areas/" + a.Id.ToString("D") + "/wake", words, new Button("areas.wake", ButtonKind.Tonal) { IconName = "sun" }) { Layout = "line" }.Write(ref h);
                else words.Write(ref h);
            }
            h.Close(Tag.Details);
        }
    }

    private sealed class Tiles(BoardView board, bool canAreas) : IComponent
    {
        public void Write(ref Html h)
        {
            var open = board.Rows.Where(r => r.Done is null && r.AreaId is not null).ToLookup(r => r.AreaId!.Value);
            h.Open(Tag.Ul); h.Class("area-tiles"u8);
            for (var k = 0; k < board.Areas.Length; k++)
            {
                var a = board.Areas[k];
                if (a.Resting) continue;
                var colour = OneList.Color(board.Areas, k);
                var late = open[a.Id].Count(r => r.Due < board.Today);
                var link = new El(Tag.A, new AreaMark(a.Icon, colour, Large: true), new El(Tag.Span, new Text(OneList.N(open[a.Id].Count()))).Class("al-count"),
                    new El(Tag.Span, new Text(a.Name)).Class("al-name")).Class("al-open").Set(Attr.Href, "/?area=" + a.Id.ToString("D"));
                if (late > 0) link.Add(new El(Tag.Span, new Say("areas.late", ("n", OneList.N(late)))).Class("al-late"));
                var tile = new El(Tag.Li, link).Class("area-tile").Class("cat-" + OneList.N(colour));
                if (canAreas) tile.Add(new El(Tag.A, new Icon("more")).Class("al-edit").Set(Attr.Href, "/settings/areas/" + a.Id.ToString("D")).Set(Attr.AriaLabel, a.Name).Flag(Attr.DataDialog));
                tile.Write(ref h);
            }
            h.Close(Tag.Ul);
            if (canAreas) h.Use("c/DialogHost.js");
        }
    }
}

/// <summary>The old place of the areas in the settings leads to "Bereiche".</summary>
[Page("/settings/areas", "items.read")]
public sealed class OldAreasPage : Page
{
    public override ValueTask Load(PageContext c) { c.Redirect("/areas"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page) { }
}

/// <summary>"Farben und Icons vorschlagen": the AI proposes for all areas, the person changes what they like and takes all over with one key; "Undo" puts back what was. Nothing changes before that press.</summary>
[Page("/areas/looks", "areas.write", PostOnly = true, MaxBody = 32768)]
public sealed class AreaLooksPage(ProposeLooks propose, SaveAreaLooks save, ListAreas list) : Page
{
    private AreaRow[] _areas = [];
    private AreaLook[] _looks = [];
    private Guid[] _sleepers = [];

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var step = form.Get("step");
        if (step == "ask")
        {
            var asked = await c.Run(propose, new None());
            if (!asked.Ok) return PageResult.From(asked.Error!);
            (_areas, _looks, _sleepers) = (asked.Value.Areas, asked.Value.Looks, asked.Value.Sleepers);
            return PageResult.Render();
        }
        // "take": the rows of the window; "back": the Undo, the old looks in the address
        var looks = step == "take" ? Posted(form) : Parse(c.Query("v"));
        var now = await c.Run(list, new None());
        if (!now.Ok) return PageResult.From(now.Error!);
        var was = string.Join(',', looks.Join(now.Value, l => l.Id, a => a.Id, (_, a) => $"{a.Id:N}.{a.Icon}.{a.Color?.ToString(CultureInfo.InvariantCulture) ?? ""}.{(a.Resting ? 1 : 0)}"));
        var saved = await c.Run(save, new AreaLooksInput(looks));
        if (!saved.Ok) return PageResult.From(saved.Error!);
        return step == "take"
            ? PageResult.Redirect("/areas", "hint.saved", null, new HintAction("/areas/looks?v=" + was, "common.undo", Post: true))
            : PageResult.Redirect("/areas", "hint.saved");
    }

    private static int? Colour(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static AreaLook[] Posted(FormData form)
    {
        var looks = new List<AreaLook>();
        for (var k = 0; k < 100 && Guid.TryParse(form.Get("id" + k), out var id); k++) looks.Add(new AreaLook(id, form.Get("i" + k), Colour(form.Get("c" + k)), form.Get("r" + k) is "1" or "on" or "true"));
        return [.. looks];
    }

    private static AreaLook[] Parse(string? v) =>
        [.. (v ?? "").Split(',').Select(p => p.Split('.')).Where(p => p.Length == 4 && Guid.TryParse(p[0], out _)).Select(p => new AreaLook(Guid.Parse(p[0]), p[1], Colour(p[2]), p[3] == "1"))];

    public override void Define(PageBody page)
    {
        page.Title("looks.title").Back("/areas").Layout("narrow stack");
        var icons = SaveArea.Icons.Select(i => new Choice(i, "icon." + i, i)).ToArray();
        var colours = Enumerable.Range(0, 10).Select(n => new Choice(OneList.N(n), "color." + OneList.N(n))).Prepend(new Choice("", "color.none")).ToArray();
        var rows = new List<IComponent> { new HiddenField("step", "take") };
        for (var k = 0; k < _looks.Length; k++)
        {
            var n = OneList.N(k);
            var look = _looks[k];
            rows.Add(new El(Tag.Div, new AreaMark(look.Icon, look.Color, Large: true), new El(Tag.Strong, new Text(_areas[k].Name)), new HiddenField("id" + n, look.Id.ToString("D")),
                new FormSelect("i" + n, "areas.icon", Form, icons, look.Icon), new FormSelect("c" + n, "areas.colour", Form, colours, look.Color is { } col ? OneList.N(col) : "")).Class("looks-row"));
            if (_areas[k].Resting) rows.Add(new HiddenField("r" + n, "1"));
            else if (_sleepers.Contains(look.Id)) rows.Add(new FormCheck("r" + n, "looks.rest", Form, false));
        }
        rows.Add(new El(Tag.Div, new LinkButton("/areas", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("looks.take", ButtonKind.Primary) { IconName = Ic.Check }).Class("cluster"));
        page.Add(new Card(null, new Form("/areas/looks", [.. rows]) { Layout = "stack" }));
    }
}

/// <summary>
/// An icon and a name in a table cell, the ONE place of <c>.cell-icon</c> (areas, labels, the rows of a list that cannot be ticked): the icon stands in the room of a tick ring, so every name starts at the same edge. With <c>href</c> the name is a link
/// (<c>dialog</c>: over the page), <c>sub</c> stands under it.
/// </summary>
internal static class NameCell
{
    public static void Write(ref Html h, IComponent? icon, IComponent name, string? href = null, bool dialog = false, IComponent? sub = null, string? anchor = null)
    {
        h.Open(Tag.Div); h.Class("cell-icon"u8);
        if (anchor is not null) h.Set(Attr.Id, anchor);
        icon?.Write(ref h);
        h.Open(Tag.Div);
        if (href is not null)
        {
            h.Open(Tag.A); h.Set(Attr.Href, href);
            if (dialog) { h.Use("c/DialogHost.js"); h.Flag(Attr.DataDialog); }
            name.Write(ref h);
            h.Close(Tag.A);
        }
        else name.Write(ref h);
        sub?.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>Adding an area, as a dialog over the list (decision 483).</summary>
[Page("/settings/areas/new", "areas.write", MaxBody = 4096)]
public sealed class AreaNewPage(SaveArea save) : Page
{
    private static readonly Choice[] Whose = [new("household", "form.household"), new("mine", "form.mine")];

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    internal static AreaInput Input(Guid? id, FormData form, bool household)
    {
        var rests = form.Get("resting") is "1" or "on" or "true";
        var (colour, icon, valid) = MarkChoice.Read(form, SaveArea.Icons);
        return new AreaInput(id, form.Get("name"), valid ? icon ?? "home" : "", household, valid ? colour ?? -1 : null, rests);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, Input(null, form, form.Get("whose") != "mine"));
        return result.Ok ? PageResult.Redirect("/areas", "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "area-form";
        page.Title("areas.new").AddDialog(new DialogCard("areas.new", "/areas",
            [new Form("/settings/areas/new",
                new FormControl("name", "areas.name", Form, maxLength: 60).Required().Hints("off"),
                new MarkChoice(Form, SaveArea.Icons, "", "home"),
                new FormSwitch("resting", "areas.resting", Form, false),
                new Muted("areas.resting_hint"),
                new FormSegmented("whose", "form.whose", Form, Whose, "household")) { Id = id }],
            [], [new LinkButton("/areas", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("areas.add", ButtonKind.Primary) { FormId = id, IconName = Ic.Plus }], 's'));
    }
}

/// <summary>Renames an area and changes its symbol, as a dialog over the list (decision 483); removing it is the button in the dialog's foot, which asks first.</summary>
[Page("/settings/areas/{id:guid}", "areas.write", MaxBody = 4096)]
public sealed class AreaEditPage(ListAreas areas, SaveArea save) : Page
{
    private AreaRow _area = default!;

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = a.Value.FirstOrDefault(x => x.Id == id);
        if (found is null) { c.Fail(Base.Core.Error.NotFound()); return; }
        _area = found;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, AreaNewPage.Input(c.RouteGuid("id") ?? Guid.Empty, form, false));
        return result.Ok ? PageResult.Redirect("/areas", "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var at = "/settings/areas/" + _area.Id.ToString("D");
        page.TitleOf(_area.Name).AddDialog(new DialogCard("areas.edit", "/areas",
            [new Form(at,
                new FormControl("name", "areas.name", Form, maxLength: 60, start: _area.Name).Required().Hints("off"),
                new MarkChoice(Form, SaveArea.Icons, _area.Color?.ToString(CultureInfo.InvariantCulture) ?? "", _area.Icon),
                new FormSwitch("resting", "areas.resting", Form, _area.Resting),
                new Muted("areas.resting_hint")) { Id = "area-edit-form" }],
            [new LinkButton(at + "/delete", "areas.remove_row", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }],
            [new LinkButton("/areas", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("areas.save", ButtonKind.Primary) { FormId = "area-edit-form", IconName = Ic.Check }], 's'));
    }
}

/// <summary>Removing an area: the small question that names it (decision 485), then the post; its items stay, without an area.</summary>
[Page("/settings/areas/{id:guid}/delete", "areas.write", MaxBody = 4096)]
public sealed class AreaDeletePage(ListAreas areas, DeleteArea delete) : Page
{
    private AreaRow _area = default!;

    public override async ValueTask Load(PageContext c)
    {
        var a = await c.Run(areas, new Base.Service.None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = a.Value.FirstOrDefault(x => x.Id == id);
        if (found is null) { c.Fail(Base.Core.Error.NotFound()); return; }
        _area = found;
    }

    public override void Define(PageBody page) =>
        page.TitleOf(_area.Name).AddDialog(new Confirm("areas.remove_title", "areas.remove_text", "n", _area.Items.ToString(System.Globalization.CultureInfo.InvariantCulture), "areas.remove_row", "/settings/areas/" + _area.Id.ToString("D") + "/delete", "/areas")
        { IconName = Ic.Trash, TitleValues = [("name", _area.Name)] });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/areas", "hint.removed_area") : PageResult.From(result.Error!);
    }
}

/// <summary>Wakes a resting area.</summary>
[Page("/areas/{id:guid}/wake", "areas.write", PostOnly = true, MaxBody = 4096)]
public sealed class AreaWakePage(ListAreas areas, SaveArea save) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var all = await c.Run(areas, new None());
        if (!all.Ok) return PageResult.From(all.Error!);
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (all.Value.FirstOrDefault(a => a.Id == id) is not { } area) return PageResult.From(Base.Core.Error.NotFound());
        var result = await c.Run(save, new AreaInput(id, area.Name, area.Icon, area.Household, null, false));
        return result.Ok ? PageResult.Redirect("/areas", "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) { }
}
