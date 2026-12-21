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

    public static IComponent Tip(string id, string key) => Todo.Components.Tip.Alone(id, key);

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

/// <summary>The connection: not set up, not connected, one step left, connect again, or connected with its last and next sync; always with the line about what is sent and the link to the privacy page.</summary>
internal sealed class Connection(GoogleCard card) : IComponent
{
    public void Write(ref Html h)
    {
        List<IComponent> parts = [];
        if (card.FlowWaiting)
            parts.Add(new Notice("ok", new El(Tag.B, new T("google.finish.title")), new Text(" "), new T("google.finish.text"), GBits.Cluster(GBits.Post("finish", "google.finish.go", ButtonKind.Primary, Ic.Check))));
        if (!card.Configured) parts.Add(new Notice("", new T("google.unset")));
        else if (card.Status == "none" && !card.FlowWaiting) parts.Add(new Notice("accent", new El(Tag.B, new T("google.none.title")), new Text(" "), new T("google.none.text"), ConnectCluster("google.connect")));
        else if (card.Status == "needs_reconnect") parts.Add(new Notice("warn", new El(Tag.B, new T("google.again.title")), new Text(" "), new T("google.again.text"), ConnectCluster("google.again.go")));
        else if (card.Status == "connected") Connected(parts);
        parts.Add(Todo.Components.Tip.Alone("conn-tip", "google.conn.hint", new LinkButton("/privacy", "google.privacy", ButtonKind.Quiet)));
        new Card("google.conn", [.. parts]) { Id = "g-conn" }.Write(ref h);
    }

    // the connect is a form of its own door (the session's token and the own origin are checked there)
    private static IComponent ConnectCluster(string label) =>
        GBits.Cluster(new Form(OutsidePaths.Connect(GoogleProvider.Name), new Button(label, ButtonKind.Primary) { IconName = "cloud" }) { Layout = "" });

    private void Connected(List<IComponent> parts)
    {
        var sub = GBits.Words((ref Html h) =>
        {
            if (card.LastSyncAt is { } last) { h.T("google.last_sync"); h.Text(" "); h.Ago(last); } else h.T("google.not_yet");
            if (card.NextSyncAt is { } next)
            {
                h.Text(" · ");
                if (next > h.Context.Now) { h.T("google.next_sync"); h.Text(" "); h.Ago(next); } else h.T("google.next_due");
            }
        });
        parts.Add(new RowList(new Base.Ui.ListRow(new Lead("cloud"), new T("google.connected"), sub, new Badge("google.badge.connected", "ok"))));
        // Google was busy or could not be reached: the sync tries again by itself (the class of the last error is kept, never Google's own words)
        parts.Add(GBits.Words((ref Html h) =>
        {
            if (card.LastError is { Length: > 0 } && card.NextSyncAt is { } retry && retry > h.Context.Now)
                new Notice("", new T("google.busy"), new Text(" "), new T("google.busy_next"), new Text(" "), new AgoOf(retry)).Write(ref h);
        }));
        // "connect again" while connected: a fresh grant for the SAME account keeps every list, link and pair (FinishGoogle: only another account drops them)
        parts.Add(GBits.Cluster(GBits.Post("sync", "google.sync", ButtonKind.Tonal, Ic.Refresh),
            new Form(OutsidePaths.Connect(GoogleProvider.Name), new Button("google.again.go", ButtonKind.Quiet) { IconName = "cloud" }) { Layout = "" },
            new LinkButton(GoogleProvider.ReturnPath + "/disconnect", "google.disconnect", ButtonKind.QuietDanger) { IconName = "power", Dialog = true }));
    }
}

/// <summary>A moment as "in 4 minutes", inside a sentence of the frame.</summary>
internal sealed class AgoOf(DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) => h.Ago(at);
}

/// <summary>The task lists of the Google account: a linked one with its area and a badge, an unlinked one with "Link…"; "Look for new lists"; a note for a big list and for one that is gone.</summary>
internal sealed class Lists(GoogleCard card) : IComponent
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
                ? [new LinkButton(GoogleProvider.ReturnPath + "?link=" + l.Id.ToString("D") + "#g-link", "google.link", ButtonKind.Tonal)]
                : [l.State == "gone" ? new Badge("google.badge.gone", "gone") { IconName = Ic.Alert }
                    : l.State == "catching_up" ? new Badge("google.badge.reading", "wait") { IconName = Ic.Clock }
                    : new Badge("google.badge.in_step", "ok") { IconName = Ic.Check },
                   GBits.Post("unlink", "google.unlink", ButtonKind.Quiet, null, ("list", l.Id.ToString("D")))];
            rows.Add(new Base.Ui.ListRow(new Lead(Ic.List), new Text(l.Title), sub, end));
        }
        if (rows.Count > 0) parts.Add(new RowList(rows)); else parts.Add(GBits.Empty("google.lists.empty"));
        foreach (var l in card.Lists)
        {
            if (l.State == "catching_up" && l.Chosen) parts.Add(new Notice("warn", new El(Tag.B, new Say("google.big.title", ("title", l.Title))), new Text(" "), new T("google.big.text")));
            else if (l.State == "gone" && l.Chosen) parts.Add(new Notice("warn", new El(Tag.B, new Say("google.gone.title", ("title", l.Title))), new Text(" "), new T("google.gone.text")));
        }
        parts.Add(GBits.Tip("lists-tip", "google.lists.hint"));
        parts.Add(GBits.Cluster(GBits.Post("refresh", "google.refresh", ButtonKind.Tonal, Ic.Refresh)));
        new Card("google.lists", [.. parts]) { Id = "g-lists" }.Write(ref h);
    }
}

/// <summary>How the sync behaves, as it is built: ticks go both ways, a task deleted in Google removes the item here (hidden, with Undo), and what a chore does. These are not switches: there is nothing to switch (docs/GOOGLE-SYNC.md, section 2).</summary>
internal sealed class Behaviour : IComponent
{
    public void Write(ref Html h)
    {
        GBits.Section("g-how", "google.how",
            new RowList(Row("google.how.ticks", "google.how.ticks_text"), Row("google.how.deleted", "google.how.deleted_text")), new Notice("", new T("google.chore"))).Write(ref h);
    }

    private static Base.Ui.ListRow Row(string title, string text) => new(new Lead(Ic.CheckCircle), new T(title), new T(text));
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
internal sealed class Events(SyncLine[] lines) : IComponent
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
        new Card("google.events", new RowList(list), GBits.Tip("events-tip", "google.events.hint")) { Id = "g-log" }.Write(ref h);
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
