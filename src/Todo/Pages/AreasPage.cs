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
/// "Bereiche": the areas as tabs over the board. "Alle" has a column per area, a tab of one area the columns of the days. The tasks without an area have a tab of their own, the resting areas are behind "Ruht".
/// A new area and the AI's symbols and colours stand in "Alle"; the key that changes an area stands in its tab.
/// </summary>
[Budget(Kb = 900, Calls = 8, Trips = 9)]
[Page("/areas", "items.read")]
public sealed class AreasPage(ReadBoard read, ReadDone readDone, ReadItemRow readRow, ReadTidyState readTidy, TodoBadges badges, ReadAiChoice readAi, FamilySize family, LastView last) : BoardPage(read, readDone, readRow, readTidy, badges, readAi, family, last)
{
    private bool _canAreas, _looks;
    private BoardArea? _area;

    private protected override string Path => "/areas";

    private protected override string TitleKey => "nav.areas";

    public override async ValueTask Load(PageContext c)
    {
        _canAreas = c.Allows("areas.write");
        await base.Load(c);
        if (Board is null) return;
        _looks = _canAreas && Tab is null && Alike(Board.Areas) && AiAvailable;
    }

    /// <summary>At least three areas share a symbol or have no colour.</summary>
    internal static bool Alike(BoardArea[] areas) => areas.GroupBy(a => a.Icon).Any(g => g.Count() >= 3) || areas.Count(a => a.Color is null) >= 3;

    private static IComponent Mark(BoardArea[] areas, int at) => new AreaMark(areas[at].Icon, OneList.Color(areas, at));

    private protected override OneList Make()
    {
        _area = Guid.TryParse(Tab, out var id) ? Array.Find(Board.Areas, a => a.Id == id) : null;
        if (_area is { } one) return Start(r => r.AreaId == one.Id, hideArea: true, tab: Tab);
        // an area that is gone leads to "Alle"
        if (Tab is not (null or "none" or "rest") || Tab == "rest" && !Board.Areas.Any(a => a.Resting)) Tab = null;
        if (Tab == "none") return Start(r => r.AreaId is null, hideArea: true, tab: Tab);
        List<OneList.Group> groups = [];
        for (var k = 0; k < Board.Areas.Length; k++)
        {
            var a = Board.Areas[k];
            if (!a.Resting) groups.Add(new(a.Id.ToString("D"), Mark(Board.Areas, k), a.Name, r => r.AreaId == a.Id));
        }
        groups.Add(new("none", new AreaMark(Ic.Inbox, null), null, r => r.AreaId is null));
        return Start(groups: groups, tab: Tab);
    }

    private protected override DoneQuery AskDone()
    {
        var asked = base.AskDone();
        Guid[]? of = _area is { } one ? [one.Id] : Tab == "none" ? [Guid.Empty] : Tab == "rest" ? [.. Board.Areas.Where(a => a.Resting).Select(a => a.Id)] : null;
        return of is null ? asked : asked with { Areas = of };
    }

    private protected override void Body(PageBody page)
    {
        var open = List.Filter().ToArray();
        var awake = Board.Areas.Where(a => !a.Resting).Select(a => a.Id).ToHashSet();
        var bare = open.Count(r => r.AreaId is null);
        int? Open(int n) => Done ? null : n;
        List<TabItem> tabs = [new(TabHref(null), new AreaMark(Ic.List, 2), new T("list.all"), Open(open.Count(r => r.AreaId is null || awake.Contains(r.AreaId.Value))), Tab is null)];
        for (var k = 0; k < Board.Areas.Length; k++)
        {
            var a = Board.Areas[k];
            var on = _area?.Id == a.Id;
            // a resting area stands behind "Ruht"; the one that is open is also in the row, so it shows what is chosen
            if (!a.Resting || on) tabs.Add(new(TabHref(a.Id.ToString("D")), Mark(Board.Areas, k), new Text(a.Name), Open(open.Count(r => r.AreaId == a.Id)), on));
        }
        // what is done without an area is found there too, whether something is open there or not
        if (bare > 0 || Tab == "none" || Done) tabs.Add(new(TabHref("none"), new AreaMark(Ic.Inbox, null), new T("areas.none"), Open(bare), Tab == "none"));
        var resting = Board.Areas.Where(a => a.Resting).ToArray();
        if (resting.Length > 0) tabs.Add(new(TabHref("rest"), new AreaMark("moon", null), new T("areas.rest"), Open(resting.Length), Tab == "rest"));

        // the keys are written twice, for the width: from 900 px in the head (both of them, the other one hidden: app.css, Board.js, so a change of tab in place finds them), below it at the end of the surface
        var edit = "/settings/areas/" + (_area?.Id ?? Guid.Empty).ToString("D");
        LinkButton Edit() => new(edit, "areas.edit", ButtonKind.Tonal) { IconName = Ic.Edit, Dialog = true };
        LinkButton New() => new("/settings/areas/new", "areas.new", ButtonKind.Tonal) { IconName = Ic.Plus, Dialog = true };
        List<IComponent> tools = [];
        if (_canAreas)
        {
            page.Action(Edit());
            page.Action(New());
            if (_area is not null) tools.Add(new OnlyPhone(Edit()));
            if (Tab is null) tools.Add(new OnlyPhone(New()));
        }
        if (Tab is null && _looks) tools.Add(new Form("/areas/looks", new HiddenField("step", "ask"), new Button("looks.ask", ButtonKind.Tonal) { IconName = Ic.Spark }) { Layout = "line" });

        List<IComponent> body = [];
        if (Done) body.Add(Shown);
        else if (Tab == "rest") body.Add(new Resting(resting, _canAreas));
        else if (Board.Areas.Length == 0 && open.Length == 0) body.Add(new EmptyState(Ic.Inbox, "areas.empty.title", "areas.empty.text"));
        else body.Add(List);
        if (tools.Count > 0) body.Add(new El(Tag.Div, [.. tools]).Class("tdb-tools"));
        page.Add(new TabbedBoard("nav.areas", [.. tabs], [.. body]) { Kind = _area is not null ? "area" : Tab is null ? "all" : "other", Edit = edit });
    }

    /// <summary>The resting areas: each leads to its tasks, a press wakes it.</summary>
    private sealed class Resting(BoardArea[] areas, bool canAreas) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("tdb-resting"u8);
            foreach (var a in areas)
            {
                var words = new El(Tag.A, new AreaMark(a.Icon, a.Color), new El(Tag.Span, new Text(a.Name))).Class("cluster").Set(Attr.Href, "/areas?t=" + a.Id.ToString("D"));
                if (canAreas) new Form("/areas/" + a.Id.ToString("D") + "/wake", words, new Button("areas.wake", ButtonKind.Tonal) { IconName = "sun" }) { Layout = "line" }.Write(ref h);
                else words.Write(ref h);
            }
            h.Close(Tag.Div);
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
