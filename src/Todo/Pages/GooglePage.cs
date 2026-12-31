using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Base.Web;
using Todo.Data;
using Todo.Google;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Settings, Google Tasks (docs/GOOGLE-SYNC.md, the mockup <c>todo/google</c> of the ui-designer): the connection, the lists to sync and linking one to a private area, how the sync behaves, what it removed (with Undo), the events,
/// and for an administrator the set-up of the Google client (the file Google lets you download, or id and secret by hand). One page, one address: every button posts here with a <c>do</c> field and the answer leads back here.
/// The connect itself is the base's door (<c>POST /outside/google/connect</c>, <see cref="OutsidePaths"/>); Google's way back lands here with <c>?outside=google&amp;result=ready|denied|failed|noclient|allowed</c>; a failure of a button leads here with <c>?google_error=…</c>.
/// Calls: the card, the client (administrators), and the areas (only while a list is being linked).
/// </summary>
// BUDGET (PERF-02): the card, what stands before a connect (the base looks up the client and the link to JulOS), the client (administrators) and the areas (while a list is linked)
[Budget(Calls = 5, Trips = 17)]
[Page(GoogleProvider.ReturnPath, "items.read")]
public sealed class GooglePage(ReadGoogleCard read, ReadOutsideWay readWay, ReadGoogleClient readClient, ListAreas areas, FinishGoogle finish, DisconnectGoogle disconnect, RefreshGoogleLists refresh, SyncGoogleNow syncNow, LinkGoogleLists linkAll, GoogleWake wake,
    LinkGoogleList link, UnlinkGoogleList unlink, SaveGoogleAiWrite aiWrite, RestoreSyncRemoval restore, SaveGoogleClient saveClient, RemoveGoogleClient removeClient, ReadRoutineAsks readAsks) : Page
{
    private const string Path = GoogleProvider.ReturnPath;

    private GoogleCard _card = default!;
    private GoogleClientView _client = new(false, "", []);
    private OutsideWay? _way;
    private string? _outcome;
    private bool _admin;
    private string _callback = "";
    private string _origin = "";
    private Guid? _linking;
    private AreaRow[] _own = [];
    private string? _error;
    private RoutineFound[] _asks = [];

    public override async ValueTask Load(PageContext c)
    {
        _admin = c.Allows(BasePermissions.Settings);
        _origin = c.Origin;
        _callback = _origin + OutsidePaths.Callback(GoogleProvider.Name);
        var shown = c.Query("google_error");
        _error = shown is { Length: > 0 and <= 60 } && (shown == "other" || Known(shown)) ? shown : null;
        // the base's callback says how it went with one of five words; on "ready" the last step presses itself (the flow waits for this session)
        _outcome = c.Query("outside") == GoogleProvider.Name && c.Query("result") is ("ready" or "denied" or "failed" or "noclient" or "allowed") and var result ? result : null;
        if (_error is null && _outcome is ("denied" or "failed")) _error = "google." + _outcome;

        var card = await c.Run(read, new None());
        if (!card.Ok) { c.Fail(card.Error!); return; }
        _card = card.Value;
        if ((await c.Run(readWay, new OutsideProviderInput(GoogleProvider.Name))) is { Ok: true } way) _way = way.Value;
        // right where the import happens: what came several times at a regular distance (the lists of the board ask the same)
        if (c.Allows("items.write") && await c.Run(readAsks, new None()) is { Ok: true } asks) _asks = asks.Value;
        // no client a moment ago: what is missing says it, and when nothing is missing any more one sentence does
        if (_error is null && _outcome == "noclient" && _way is (null or { Kind: OutsideWayKind.Ready })) _error = "google.noclient";
        if (_admin)
        {
            var client = await c.Run(readClient, new None());
            if (client.Ok) _client = client.Value;
        }
        // the form "Link a list" is asked for by the address (a plain link, no script); only a list that can be linked opens it
        if (c.QueryGuid("link") is { } id && Array.Exists(_card.Lists, l => l.Id == id && !l.Chosen && l.State != "gone"))
        {
            _linking = id;
            var a = await c.Run(areas, new None());
            if (a.Ok)
            {
                var taken = new HashSet<Guid>(_card.Lists.Where(l => l.AreaId is not null).Select(l => l.AreaId!.Value));
                _own = [.. a.Value.Where(x => !x.Household && !taken.Contains(x.Id))];
            }
        }
    }

    // ---- what the buttons post ----

    private static PageResult Back(string? hint = null, (string Name, int Value)[]? values = null, string fragment = "") =>
        hint is null ? PageResult.Redirect(Path + fragment) : PageResult.Redirect(Path + fragment, hint, values);

    /// <summary>A code the page has a text for: Todo's own (<c>google.…</c>) and the base's outside accounts (<c>outside.…</c>, <c>err.outside.…</c>).</summary>
    internal static bool Known(string code) => code.StartsWith("google.", StringComparison.Ordinal) || code.StartsWith("outside.", StringComparison.Ordinal);

    /// <summary>A failure leads back with a code the page knows how to say (a wait with its seconds); wrong fields of a form show the form again.</summary>
    private static PageResult Failed(Error e)
    {
        if (e.Kind == ErrorKind.TooMany) return PageResult.Redirect(Path, "hint.google_wait", [("n", Math.Clamp(e.RetryAfter, 1, 999))]);
        if (e.Fields is { Count: > 0 }) return PageResult.ShowAgain(e);
        return PageResult.Redirect(Path + "?google_error=" + Uri.EscapeDataString(Known(e.Code) && e.Code.Length <= 60 ? e.Code : "other"));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do") is { Length: > 0 } posted ? posted : c.Query("do"))          // the toast's Undo says it in the address
        {
            case "finish":
            {
                var r = await c.Run(finish, new None());
                return r.Ok ? PageResult.Onward(Path, "hint.google_connected") : Failed(r.Error!);          // the lists stand here now: the next step
            }
            case "disconnect":
            {
                var r = await c.Run(disconnect, new None());
                return r.Ok ? Back("hint.google_disconnected") : Failed(r.Error!);
            }
            case "sync":
            {
                var r = await c.Run(syncNow, new None());
                if (!r.Ok) return Failed(r.Error!);
                return r.Value > 0 ? Back("hint.google_wait", [("n", Math.Clamp(r.Value, 1, 999))]) : Back("hint.google_syncing");
            }
            case "refresh":
            {
                var r = await c.Run(refresh, new None());
                return r.Ok ? Back("hint.google_refreshed") : Failed(r.Error!);
            }
            case "link_all":
            {
                var lists = new List<Guid>();
                foreach (var ticked in form.GetAll(FirstLists.Name)) if (Guid.TryParse(ticked, out var one)) lists.Add(one);
                var r = await c.Run(linkAll, [.. lists]);
                if (!r.Ok) return Failed(r.Error!);
                wake.Now();
                return PageResult.Onward(Path, r.Value == 1 ? "hint.google_linked" : "hint.google_linked_n", [("n", r.Value)]);
            }
            case "link":
            {
                if (!Guid.TryParse(form.Get("list"), out var list)) return Failed(Error.NotFound());
                Guid? area = form.Get("mode") == "mine" && Guid.TryParse(form.Get("area"), out var chosen) ? chosen : null;
                if (form.Get("mode") == "mine" && area is null) return Failed(Error.Invalid("google.area", "An area is needed."));
                var r = await c.Run(link, new LinkInput(list, area, form.Get("mode") == "mine" ? null : form.Get("new_name")));
                if (!r.Ok) return Failed(r.Error!);
                wake.Now();
                return Back("hint.google_linked");
            }
            case "unlink":
            {
                if (!Guid.TryParse(form.Get("list"), out var list)) return Failed(Error.NotFound());
                var card = await c.Run(read, new None());
                var was = card.Ok ? Array.Find(card.Value.Lists, l => l.Id == list) : null;
                var r = await c.Run(unlink, list);
                if (!r.Ok) return Failed(r.Error!);
                // Undo: the same list to the same area again (the pairs an unlink kept come back, so nothing comes in twice), with the switch for the AI as it stood
                return was?.AreaId is { } area
                    ? PageResult.Redirect(Path, "hint.google_unlinked", null, new HintAction(Path + "?do=relink&list=" + list.ToString("D") + "&area=" + area.ToString("D") + (was.AiMayWrite ? "&ai=1" : ""), "common.undo", Post: true))
                    : Back("hint.google_unlinked");
            }
            case "relink":
            {
                if (c.QueryGuid("list") is not { } list || c.QueryGuid("area") is not { } area) return Failed(Error.NotFound());
                var r = await c.Run(link, new LinkInput(list, area));
                if (r.Ok && c.Query("ai") == "1") await c.Run(aiWrite, new AiWriteInput(list, true));
                if (!r.Ok) return Failed(r.Error!);
                wake.Now();
                return Back("hint.google_linked");
            }
            case "ai_write":
            {
                if (!Guid.TryParse(form.Get("list"), out var list)) return Failed(Error.NotFound());
                var r = await c.Run(aiWrite, new AiWriteInput(list, form.Get("on") == "1"));
                return r.Ok ? Back("hint.saved") : Failed(r.Error!);
            }
            case "restore":
            {
                if (!Guid.TryParse(form.Get("item"), out var item)) return Failed(Error.NotFound());
                var r = await c.Run(restore, item);
                return r.Ok ? Back("hint.restored") : Failed(r.Error!);
            }
            case "client":
            {
                var r = await c.Run(saveClient, new GoogleClientInput(form.Get("client_id"), form.Get("client_secret")));
                return r.Ok ? Back("hint.saved", fragment: "#g-admin") : Failed(r.Error!);
            }
            case "client_remove":
            {
                var r = await c.Run(removeClient, new None());
                return r.Ok ? Back("hint.google_client_removed", fragment: "#g-admin") : Failed(r.Error!);
            }
            default: return Failed(Error.Invalid("invalid", "Unknown action."));
        }
    }

    // ---- the page ----

    public override void Define(PageBody page)
    {
        if (_linking is { } id && Array.Find(_card.Lists, l => l.Id == id) is { } open) { LinkWindow(page, open); return; }
        page.Title("google.title").Sub("google.sub").Layout("narrow stack");
        if (_error is not null) page.Add(new ErrorNotice(_error));
        page.Add(new Connection(_card, _way, _outcome));
        page.Add(new RoutineAsk(_asks, Path));
        if (_asks.Length > 1) page.Add(new ActionBar(null, null, RoutineAsk.NoneOfThem));
        if (_card.Status != "none")
        {
            // nothing to link while no sync could run
            if (!FirstLists.Shown(_card)) page.Add(new Lists(_card, _way, Form));
            else if (!ConnectedLine.Rests(_card, _way)) page.Add(new FirstLists(_card, Form));
            if (_card.Removed.Length > 0) page.Add(new Removed(_card.Removed));
            if (_card.Log.Length > 0) page.Add(new Events(_card.Log));
        }
        // with the client of JulOS there is nothing to set up here; a client of its own can still be stored under "Outside accounts" of the base
        if (_admin && (_client.Present || _way is null or { Kind: OutsideWayKind.NoHub })) page.Add(AdminCard());
        Actions(page);
    }

    /// <summary>What the page can do, in its bar: sync now, look for new lists; behind the dots connect again, the privacy page and disconnect. The bar's buttons send small forms at the end of the page.</summary>
    private void Actions(PageBody page)
    {
        var actions = new List<IComponent>();
        if (_card.Status == "connected" && !ConnectedLine.Rests(_card, _way) && Array.Exists(_card.Lists, l => l.Chosen))
        {
            actions.Add(new Button("google.sync", ButtonKind.Tonal) { FormId = "g-sync", IconName = Ic.Refresh });
            page.Add(new Form(Path, new HiddenField("do", "sync")) { Id = "g-sync", Layout = "" });
        }
        if (_card.Status != "none")
        {
            actions.Add(new Button("google.refresh", ButtonKind.Tonal) { FormId = "g-refresh", IconName = Ic.Search });
            page.Add(new Form(Path, new HiddenField("do", "refresh")) { Id = "g-refresh", Layout = "" });
        }
        if (_card.Status == "connected")
        {
            // "connect again" while connected: a fresh grant for the SAME account keeps every list, link and pair (FinishGoogle: only another account drops them)
            actions.Add(new Button("google.again.go", ButtonKind.Quiet) { FormId = "g-again", IconName = "cloud", InMenu = true });
            page.Add(new OutsideWindow(GoogleProvider.Name, new Form(OutsidePaths.Connect(GoogleProvider.Name)) { Id = "g-again", Layout = "" }));
        }
        actions.Add(new LinkButton("/privacy", "google.privacy", ButtonKind.Quiet) { IconName = Ic.Shield, InMenu = true });
        if (_card.Status == "connected") actions.Add(new LinkButton(Path + "/disconnect", "google.disconnect", ButtonKind.QuietDanger) { IconName = "power", Dialog = true, InMenu = true });
        page.Add(new ActionBar(null, null, [.. actions]));
    }

    private void LinkWindow(PageBody page, GoogleListView list)
    {
        // the area this list belonged to before a disconnect or an unlink is chosen already
        var old = Array.Find(_own, a => a.Id == list.OldAreaId)?.Id;
        var fields = new List<IComponent> { new HiddenField("do", "link"), new HiddenField("list", list.Id.ToString("D")), new El(Tag.P, new Text(list.Title)) };
        if (_own.Length > 0) fields.Add(new FormSegmented("mode", "google.link.area", Form, [new("new", "google.link.new"), new("mine", "google.link.mine")], old is null ? "new" : "mine"));
        var newName = new FormControl("new_name", "google.link.name", Form, maxLength: 60, start: list.Title).Autofocus();
        fields.Add(_own.Length > 0 ? new ShownWhen(Form, "mode", ["new"], newName) : newName);
        if (_own.Length > 0)
        {
            var choices = new Choice[_own.Length];
            for (var k = 0; k < choices.Length; k++) choices[k] = new Choice(_own[k].Id.ToString("D"), "", Text: _own[k].Name);
            fields.Add(new ShownWhen(Form, "mode", ["mine"], new FormSelect("area", "google.link.which", Form, choices, old?.ToString("D") ?? choices[0].Value)));
        }
        page.Title("google.link.title").AddDialog(new DialogCard("google.link.title", Path,
            [new Form(Path, [.. fields]) { Id = "link-form", Layout = "stack" }], [new InfoTip("link-tip", "google.link.hint")],
            [new LinkButton(Path, "common.cancel", ButtonKind.Neutral) { IconName = Ic.X }, new Button("google.link.go", ButtonKind.Primary) { FormId = "link-form", IconName = Ic.Check }], 's'));
    }

    private IComponent AdminCard()
    {
        var parts = new List<IComponent>();
        if (!_client.Present)
        {
            parts.Add(GBits.Cluster(new LinkButton(OutsidePaths.Guide(GoogleProvider.Name), "google.guide", ButtonKind.Tonal), new InfoTip("admin-tip", "google.admin.text")));
        }
        else
        {
            parts.Add(new ClientValues(_client, _callback, _origin));
            // a new file: remove the client, then the base's guide shows its drop again; another client by hand is the fold below
            parts.Add(new El(Tag.Div,
                new LinkButton(Path + "/remove", "google.remove", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }).Class("cluster"));
        }
        // the fallback: the two values by hand (the secret is typed again each time and is never shown)
        parts.Add(new El(Tag.Details,
            new El(Tag.Summary, new T("google.by_hand")).Class("field-hint"),
            new Form(Path, new HiddenField("do", "client"),
                new FormControl("client_id", "google.client_id", Form, maxLength: 200).Required().Hints("off").Raw().Placeholder("google.client_id_ph"),
                Tip.Beside(new FormControl("client_secret", "google.client_secret", Form, ControlKind.Password, maxLength: 200).Required().Hints("off").NoEcho(), "secret-tip", "google.client_secret_hint"),
                new El(Tag.Div, new Button("google.save", ButtonKind.Tonal) { IconName = Ic.Check }).Class("cluster")) { Id = "client-form" }).Class("stack"));
        parts.Add(new RowList(new Base.Ui.ListRow(null, new T("google.callback"), new Text(_callback))));
        // once it is set up there is nothing to do here: the card is folded
        return _client.Present ? new FoldCard("google.admin.title", [.. parts]) { Id = "g-admin", Open = _error is not null && _card.Status == "none" } : new Card("google.admin.title", [.. parts]) { Id = "g-admin" };
    }
}
