using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Base.Web;
using Todo.Data;
using Todo.Google;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Settings, Google Tasks (docs/GOOGLE-SYNC.md, the mockup <c>todo/google</c> of the ui-designer): the connection, the lists to sync and linking one to a private area, how the sync behaves, what it removed (with Undo), the events,
/// and for an administrator the set-up of the Google client (the file Google lets you download, or id and secret by hand). One page, one address: every button posts here with a <c>do</c> field and the answer leads back here.
/// The connect itself is the base's door (<c>POST /outside/google/connect</c>, <see cref="OutsidePaths"/>); Google's way back lands here with <c>?outside=google&amp;result=ready|denied|failed|noclient</c>; a failure of a button leads here with <c>?google_error=…</c>.
/// Calls: the card, the client (administrators), and the areas (only while a list is being linked).
/// </summary>
[Page(GoogleProvider.ReturnPath, "items.read")]
public sealed class GooglePage(ReadGoogleCard read, ReadGoogleClient readClient, ListAreas areas, FinishGoogle finish, DisconnectGoogle disconnect, RefreshGoogleLists refresh, SyncGoogleNow syncNow,
    LinkGoogleList link, UnlinkGoogleList unlink, RestoreSyncRemoval restore, SaveGoogleClient saveClient, RemoveGoogleClient removeClient) : Page
{
    private const string Path = GoogleProvider.ReturnPath;

    private GoogleCard _card = default!;
    private GoogleClientView _client = new(false, "", []);
    private bool _admin;
    private string _callback = "";
    private string _origin = "";
    private Guid? _linking;
    private AreaRow[] _own = [];
    private string? _error;
    private bool _replace;

    public override async ValueTask Load(PageContext c)
    {
        _admin = c.Allows(BasePermissions.Settings);
        _origin = c.Origin;
        _callback = _origin + OutsidePaths.Callback(GoogleProvider.Name);
        _replace = c.Query("replace") == "1";
        var shown = c.Query("google_error");
        _error = shown is { Length: > 0 and <= 60 } && (shown == "other" || Known(shown)) ? shown : null;
        // the base's callback says how it went with one of four words; "ready" is the card's own "one step left" (the flow waits for this session)
        if (_error is null && c.Query("outside") == GoogleProvider.Name && c.Query("result") is ("denied" or "failed" or "noclient") and var result) _error = "google." + result;

        var card = await c.Run(read, new None());
        if (!card.Ok) { c.Fail(card.Error!); return; }
        _card = card.Value;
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
        switch (form.Get("do"))
        {
            case "finish":
            {
                var r = await c.Run(finish, new None());
                return r.Ok ? Back("hint.google_connected") : Failed(r.Error!);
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
            case "link":
            {
                if (!Guid.TryParse(form.Get("list"), out var list)) return Failed(Error.NotFound());
                Guid? area = form.Get("mode") == "mine" && Guid.TryParse(form.Get("area"), out var chosen) ? chosen : null;
                if (form.Get("mode") == "mine" && area is null) return Failed(Error.Invalid("google.area", "An area is needed."));
                var r = await c.Run(link, new LinkInput(list, area, form.Get("mode") == "mine" ? null : form.Get("new_name")));
                return r.Ok ? Back("hint.google_linked") : Failed(r.Error!);
            }
            case "unlink":
            {
                if (!Guid.TryParse(form.Get("list"), out var list)) return Failed(Error.NotFound());
                var r = await c.Run(unlink, list);
                return r.Ok ? Back("hint.google_unlinked") : Failed(r.Error!);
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
        page.Title("google.title").Sub("google.sub").Layout("narrow stack");
        if (_error is not null) page.Add(new ErrorNotice(_error));
        page.Add(new Connection(_card));
        if (_card.Status != "none")
        {
            page.Add(new Lists(_card));
            if (_linking is { } id && Array.Find(_card.Lists, l => l.Id == id) is { } open) page.Add(LinkCard(open));
            page.Add(new Behaviour());
            if (_card.Removed.Length > 0) page.Add(new Removed(_card.Removed));
            if (_card.Log.Length > 0) page.Add(new Events(_card.Log));
        }
        if (_admin) page.Add(AdminCard());
    }

    private IComponent LinkCard(GoogleListView list)
    {
        var fields = new List<IComponent> { new HiddenField("do", "link"), new HiddenField("list", list.Id.ToString("D")), new El(Tag.P, new Text(list.Title)).Class("rn") };
        if (_own.Length > 0) fields.Add(new FormSegmented("mode", "google.link.area", Form, [new("new", "google.link.new"), new("mine", "google.link.mine")], "new"));
        fields.Add(new El(Tag.Div, new FormControl("new_name", "google.link.name", Form, maxLength: 60, start: list.Title)).Class("when-new"));
        if (_own.Length > 0)
        {
            var choices = new Choice[_own.Length];
            for (var k = 0; k < choices.Length; k++) choices[k] = new Choice(_own[k].Id.ToString("D"), "", Text: _own[k].Name);
            fields.Add(new El(Tag.Div, new FormSelect("area", "google.link.which", Form, choices, choices[0].Value)).Class("when-mine"));
        }
        fields.Add(Tip.Alone("link-tip", "google.link.hint"));
        fields.Add(new El(Tag.Div, new Button("google.link.go", ButtonKind.Primary) { IconName = Ic.Check }, new LinkButton(Path, "common.cancel", ButtonKind.Quiet)).Class("cluster"));
        return new El(Tag.Section, new El(Tag.H2, new T("google.link.title")).Class("ct").Set(Attr.Id, "g-link"),
            new Form(Path, [.. fields]) { Id = "link-form", Layout = "stack link-form" }).Class("card").Class("pad").Class("stack");
    }

    private IComponent AdminCard()
    {
        var parts = new List<IComponent> { new El(Tag.H2, new T("google.admin.title")).Class("ct").Set(Attr.Id, "g-admin") };
        var drop = new FileDrop(Path + "/client", "file") { Accept = ".json,application/json", TitleKey = "google.drop.title", HintKey = "google.drop.hint", SubmitKey = "google.drop.send",
            Hidden = [(StepUpRule.ButtonField, "outside.client")] };   // the send button is the confirmation (decision 465): a file cannot ride along a "Really?" question, which posts only text fields
        if (!_client.Present)
        {
            parts.Add(Tip.Alone("admin-tip", "google.admin.text"));
            parts.Add(GBits.Cluster(new LinkButton(GoogleSetup.GuidePath, "google.guide", ButtonKind.Tonal)));
            parts.Add(drop);
        }
        else
        {
            parts.Add(new ClientValues(_client, _callback, _origin));
            parts.Add(_replace ? drop : new El(Tag.Div,
                new LinkButton(Path + "?replace=1#g-admin", "google.replace", ButtonKind.Tonal) { IconName = Ic.Refresh },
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
        return new El(Tag.Section, [.. parts]).Class("card").Class("pad").Class("stack");
    }
}
