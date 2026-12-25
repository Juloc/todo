using Base.Ui;
using Base.Web;
using Todo.Google;

namespace Todo.Pages;

// The parts of the Google page (GooglePage.cs): the base's Card, RowList, ListRow, Lead, Badge and Notice; the page names no class of its own (only the layout helper cluster).

/// <summary>The small pieces every part writes.</summary>
internal static class GBits
{
    public static IComponent Cluster(params IComponent[] buttons) => new El(Tag.Div, buttons).Class("cluster");

    /// <summary>A sentence that says the list is empty (not a help line: it stands where the rows would).</summary>
    public static IComponent Empty(string key) => new QuietLine(Ic.Info, new T(key));

    /// <summary>A part written straight into the writer, as a child of a base part (a row's second line, with a moment or a plural in it).</summary>
    public static IComponent Words(PutWords put) => new Inline(put);

    public static IComponent Post(string action, string labelKey, ButtonKind kind, string? icon, params (string, string)[] fields) =>
        new PostButton(GoogleProvider.ReturnPath, labelKey) { Kind = kind, Mini = false, IconName = icon, Fields = [("do", action), .. fields] };

    public static IComponent Section(string id, string titleKey, params IComponent[] body) => new Card(titleKey, body) { Id = id };
}

/// <summary>What a row's text writes into the writer.</summary>
internal delegate void PutWords(ref Html h);

internal sealed class Inline(PutWords put) : IComponent
{
    public void Write(ref Html h) => put(ref h);
}

/// <summary>A failure or a refusal the page was sent back with: a code that has a text (<c>err.google.…</c>), else the plain "something went wrong". Never any word that came from the address.</summary>
internal sealed class ErrorNotice(string code) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("notice"u8); h.Class("danger"u8); h.Set(Attr.Role, "alert");
        Icon.Write(ref h, Ic.XCircle);
        h.Open(Tag.Div); h.Class("notice-text"u8);
        if (code == "other" || !h.TryT("err." + code)) h.T("google.err_generic");
        h.Close(Tag.Div); h.Close(Tag.Div);
    }
}

/// <summary>The connection: what is missing before a connect (the base's part, also when the Tasks API is off at Google), not connected, one step left, connect again, or connected with its last and next sync; always with the line about what is sent and the link to the privacy page.</summary>
internal sealed class Connection(GoogleCard card, OutsideWay? way, string? outcome) : IComponent
{
    public void Write(ref Html h)
    {
        List<IComponent> parts = [];
        if (card.FlowWaiting && outcome == "ready") parts.Add(new OutsideFinish(GoogleProvider.ReturnPath));          // presses itself; without script one button
        else if (card.FlowWaiting)
            parts.Add(new Notice("ok", new El(Tag.B, new T("google.finish.title")), new Text(" "), new T("google.finish.text"), GBits.Cluster(GBits.Post("finish", "google.finish.go", ButtonKind.Primary, Ic.Check))));
        // the hub had none a moment ago: a press asks it again, so the button stays
        var can = way is null or { Kind: OutsideWayKind.Ready or OutsideWayKind.HubHasNone };
        if (way is { Kind: not OutsideWayKind.Ready }) parts.Add(new OutsideMissing(way, GoogleProvider.Name));
        if (can && card.Status == "none" && !card.FlowWaiting) parts.Add(new Notice("accent", new El(Tag.B, new T("google.none.title")), new Text(" "), new T("google.none.text"), ConnectCluster("google.connect")));
        else if (can && card.Status == "needs_reconnect") parts.Add(new Notice("warn", new El(Tag.B, new T("google.again.title")), new Text(" "), new T("google.again.text"), ConnectCluster("google.again.go")));
        else if (card.Status == "connected") parts.Add(new Live(GoogleLive.Connection, card, way, new ConnectedLine(card, way)));
        new Card("google.conn", [.. parts]) { Id = "g-conn", Action = new InfoTip("conn-tip", "google.conn.hint") }.Write(ref h);
    }

    // the base's form of its own door; in the window of a desk and in the installed app it opens a window of its own
    private static IComponent ConnectCluster(string label) => GBits.Cluster(new OutsideConnectForm(GoogleProvider.Name, label) { IconName = "cloud" });
}

/// <summary>
/// The line of a connection: working ("is being synced now"), in step with its last and next run, or at rest because the access it was made with is not there any more (JulOS gives no client any more, or this installation has none): then nothing
/// says "connected". The same markup at load and from <see cref="GoogleStatePart"/>.
/// </summary>
internal sealed class ConnectedLine(GoogleCard card, OutsideWay? way) : IComponent
{
    /// <summary>The access is gone: no run can work until it is back.</summary>
    public static bool Rests(GoogleCard card, OutsideWay? way) => card.Status == "connected" && way is { Kind: OutsideWayKind.HubHasNone or OutsideWayKind.NeedsHubRight or OutsideWayKind.NoHub };

    /// <summary>A run is due or under way: the page listens for its end.</summary>
    public static bool Works(GoogleCard card, OutsideWay? way, DateTimeOffset now) => card.Status == "connected" && !Rests(card, way) && Array.Exists(card.Lists, l => l.Chosen) && card.NextSyncAt is { } next && next <= now;

    public void Write(ref Html h)
    {
        var rests = Rests(card, way);
        var works = Works(card, way, h.Context.Now);
        var sub = GBits.Words((ref Html w) =>
        {
            if (works) { w.T("google.now"); return; }
            if (card.LastSyncAt is { } last) { w.T("google.last_sync"); w.Text(" "); w.Ago(last); } else w.T("google.not_yet");
            if (!rests && Array.Exists(card.Lists, l => l.Chosen) && card.NextSyncAt is { } next) { w.Text(" · "); w.T("google.next_sync"); w.Text(" "); w.Ago(next); }
        });
        new RowList(new Base.Ui.ListRow(new Lead("cloud"), new T(rests ? "google.rests" : "google.connected"), sub)).Write(ref h);
        // Google was busy or could not be reached: the sync tries again by itself (the class of the last error is kept, never Google's own words)
        if (!rests && card.LastError is { Length: > 0 } && card.NextSyncAt is { } retry && retry > h.Context.Now)
            new Notice("", new T("google.busy"), new Text(" "), new T("google.busy_next"), new Text(" "), new AgoOf(retry)).Write(ref h);
    }
}

/// <summary>A moment as "in 4 minutes", inside a sentence of the frame.</summary>
internal sealed class AgoOf(DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) => h.Ago(at);
}

/// <summary>
/// The first thing after a connect: every list of the account with a tick, and ONE key that brings them in at once. Each goes to the area it belonged to before, else to a new one of its name; "Link…" of a single list, with a choice of the area, comes
/// afterwards.
/// </summary>
internal sealed class FirstLists(GoogleCard card, FormState form) : IComponent
{
    public const string Name = "lists";

    /// <summary>Nothing is linked and there is something to link.</summary>
    public static bool Shown(GoogleCard card) => card.Status == "connected" && !Array.Exists(card.Lists, l => l.Chosen) && Array.Exists(card.Lists, l => l.State != "gone");

    public void Write(ref Html h)
    {
        var rows = new List<CheckRow>();
        foreach (var l in card.Lists)
        {
            if (l.State == "gone") continue;
            rows.Add(new CheckRow(l.Id.ToString("D"), null, true, l.Title, h.Plain(l.OldAreaId is null ? "google.first.new" : "google.first.old")));
        }
        new Card("google.first.title", new Form(GoogleProvider.ReturnPath, new HiddenField("do", "link_all"), new CheckList(Name, "google.first.text", form, [.. rows]),
            new Button("google.first.go", ButtonKind.Primary) { IconName = Ic.Refresh, Wide = true }) { Id = "first-form", Layout = "stack" }) { Id = "g-lists", Action = new InfoTip("lists-tip", "google.lists.hint") }.Write(ref h);
    }
}

/// <summary>The task lists of the Google account: a linked one with its area, the switch for the AI and a badge when something is up, an unlinked one with "Link…"; "Look for new lists"; a note for a big list and for one that is gone.</summary>
internal sealed class Lists(GoogleCard card, OutsideWay? way, FormState form) : IComponent
{
    public void Write(ref Html h) =>
        new Card("google.lists", new Live(GoogleLive.Lists, card, way, new ListsBody(card, form))) { Id = "g-lists", Action = new InfoTip("lists-tip", "google.lists.hint") }.Write(ref h);
}

/// <summary>A piece that is written again when the sync says it is through; it listens only while a run is due or under way.</summary>
internal sealed class Live(string region, GoogleCard card, OutsideWay? way, IComponent piece) : IComponent
{
    public void Write(ref Html h) =>
        new LiveRegion(region, GoogleLive.Address + "?piece=" + region, ConnectedLine.Works(card, way, h.Context.Now) ? GoogleLive.Stream : null, piece).Write(ref h);
}

/// <summary>What the card of the lists holds. The same markup at load and from <see cref="GoogleStatePart"/>.</summary>
internal sealed class ListsBody(GoogleCard card, FormState form) : IComponent
{
    public void Write(ref Html h)
    {
        List<IComponent> parts = [];
        List<IComponent> rows = [];
        foreach (var l in card.Lists)
        {
            if (l.State == "gone" && !l.Chosen) continue;            // a list Google no longer has and that was never linked: nothing to show
            var sub = GBits.Words((ref Html w) =>
            {
                if (l.Chosen)
                {
                    w.T("google.list.area", "name", l.AreaName ?? "");
                    w.Text(" · "); w.Plural("google.tasks", l.Tasks);
                    if (l.SyncedAt is { } at) { w.Text(" · "); w.T("google.last_read"); w.Text(" "); w.Ago(at); }
                }
                else w.T("google.not_synced");
            });
            IComponent[] end = !l.Chosen
                ? [new LinkButton(GoogleProvider.ReturnPath + "?link=" + l.Id.ToString("D"), "google.link", ButtonKind.Tonal) { Dialog = true }]
                : [.. (IComponent[])(l.State == "gone" ? [new Badge("google.badge.gone", "gone") { IconName = Ic.Alert }] : l.State == "catching_up" ? [new Badge("google.badge.reading", "wait") { IconName = Ic.Clock }] : []),          // a list in step says nothing
                   // the person's switch for the AI, saved at once; the label names it, the row says which list
                   new Form(GoogleProvider.ReturnPath, new HiddenField("do", "ai_write"), new HiddenField("list", l.Id.ToString("D")), new FormSwitch("on", "google.ai_write", form, l.AiMayWrite)) { Id = "ai-" + l.Id.ToString("N"), Autosave = true, Layout = "" },
                   GBits.Post("unlink", "google.unlink", ButtonKind.Quiet, null, ("list", l.Id.ToString("D")))];
            rows.Add(new Base.Ui.ListRow(new Lead(Ic.List), new Text(l.Title), sub, end));
        }
        if (rows.Count > 0) parts.Add(new RowList(rows)); else parts.Add(GBits.Empty("google.lists.empty"));
        foreach (var l in card.Lists)
        {
            if (l.State == "catching_up" && l.Chosen) parts.Add(new Notice("warn", new El(Tag.B, new Say("google.big.title", ("title", l.Title))), new Text(" "), new T("google.big.text")));
            else if (l.State == "gone" && l.Chosen) parts.Add(new Notice("warn", new El(Tag.B, new Say("google.gone.title", ("title", l.Title))), new Text(" "), new T("google.gone.text")));
        }
        foreach (var part in parts) part.Write(ref h);
    }
}

/// <summary>The items removed because Google deleted their task, each with "Undo" for 30 days.</summary>
internal sealed class Removed(RemovedView[] rows) : IComponent
{
    public void Write(ref Html h)
    {
        List<IComponent> list = [];
        foreach (var r in rows)
        {
            var sub = GBits.Words((ref Html w) =>
            {
                w.T("google.removed_at"); w.Text(" "); w.Ago(r.At);
                var left = Math.Max(1, 30 - (int)(w.Context.Now - r.At).TotalDays);
                w.Text(" · "); w.Plural("google.restore_days", left);
            });
            list.Add(new Base.Ui.ListRow(new Lead(Ic.Trash), new Text(r.Title), sub,
                new PostButton(GoogleProvider.ReturnPath, "common.undo") { Kind = ButtonKind.Tonal, Mini = false, Fields = [("do", "restore"), ("item", r.ItemId.ToString("D"))] }));
        }
        new Card("google.removed", new RowList(list)) { Id = "g-removed" }.Write(ref h);
    }
}

/// <summary>The newest events of the sync: a short line each, never the text of a task. The words come from the kind of the event, in the person's language.</summary>
internal sealed class Events(Todo.Google.SyncLine[] lines) : IComponent
{
    public void Write(ref Html h)
    {
        List<IComponent> list = [];
        foreach (var l in lines)
        {
            var (icon, kind, badge) = l.Kind switch
            {
                "conflict" => (Ic.Alert, "gone", "conflict"),
                "removed" => (Ic.Trash, "no", "removed"),
                "closed" => (Ic.Check, "no", "closed"),
                "error" => (Ic.Alert, "danger", "error"),
                "skipped" => (Ic.Info, "no", "skipped"),
                "connected" => (Ic.CheckCircle, "ok", "connected"),
                _ => (Ic.Info, "no", "other"),
            };
            var sub = GBits.Words((ref Html w) => { w.T("google.ev." + badge + "_text"); w.Text(" · "); w.Stamp(l.At); });
            list.Add(new Base.Ui.ListRow(new Lead(icon), new T("google.ev." + badge), sub, new Badge("google.ev." + badge + "_badge", kind)));
        }
        new Card("google.events", new RowList(list)) { Id = "g-log", Action = new InfoTip("events-tip", "google.events.hint") }.Write(ref h);
    }
}

/// <summary>What is known of the stored client: its id shortened, "stored, encrypted" for the secret (which is never read back), and whether the file's return addresses hold this Todo's own callback.</summary>
internal sealed class ClientValues(GoogleClientView client, string callback, string origin) : IComponent
{
    public void Write(ref Html h)
    {
        List<ValueLine> lines =
        [
            Line("google.client_id", null, client.ClientIdShort, null, null, null),
            Line("google.client_secret", "google.secret_never", null, "google.secret_stored", "ok", null),
        ];
        if (client.RedirectUris.Length == 0) lines.Add(Line("google.return", "google.return_unknown", null, null, null, null));
        else
        {
            var match = OutsideClientFile.HoldsCallback(client.RedirectUris, callback);
            lines.Add(Line("google.return", null, callback, match ? "google.return_ok" : "google.return_bad", match ? "ok" : "gone", match ? Ic.Check : Ic.Alert));
        }
        new ValuesBox([.. lines]).Write(ref h);
        if (client.RedirectUris.Length > 0 && !OutsideClientFile.HoldsCallback(client.RedirectUris, callback))
        {
            var listed = string.Join(", ", client.RedirectUris.Take(3)) + (client.RedirectUris.Length > 3 ? " …" : "");
            new Notice("warn", new El(Tag.B, new T("google.mismatch.title")), new Text(" "), new Say("google.mismatch.text", ("listed", listed), ("origin", origin))).Write(ref h);
        }
    }

    private static ValueLine Line(string titleKey, string? noteKey, string? value, string? badgeKey, string? badgeKind, string? icon)
    {
        IComponent shown = noteKey is not null ? new T(noteKey) : new Text(value ?? "");
        return new ValueLine(new T(titleKey), badgeKey is null ? shown : GBits.Words((ref Html w) =>
        {
            shown.Write(ref w); w.Text(" ");
            new Badge(badgeKey, badgeKind ?? "") { IconName = icon }.Write(ref w);
        }));
    }
}
