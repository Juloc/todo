using Base.Ui;
using Base.Web;
using Todo.Google;

namespace Todo.Pages;

// The parts of the Google page (GooglePage.cs). Written like the base's rows: straight into the writer, text keys, nothing built per row that the answer does not need. The classes (list, row, dot, rn, rm, row-end,
// notice, badge, cluster, field-hint, drop, vals) are the kit's; the page invents none.

/// <summary>The small pieces every part writes.</summary>
internal static class GBits
{
    /// <summary>The start of a row of a list: the round icon at the left.</summary>
    public static void RowStart(ref Html h, Tag row, string icon)
    {
        h.Open(row); h.Class("row"u8);
        h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, icon); h.Close(Tag.Span);
    }

    public static void TextStart(ref Html h) { h.Open(Tag.Span); h.Class("g"u8); }

    public static void Line(ref Html h, string css, string key) { h.Open(Tag.Span); h.Class(css); h.T(key); h.Close(Tag.Span); }

    public static void BadgeWith(ref Html h, string key, string kind, string? icon)
    {
        h.Open(Tag.Span); h.Class("badge"u8); h.Class(kind);
        if (icon is not null) Icon.Write(ref h, icon);
        h.T(key);
        h.Close(Tag.Span);
    }

    public static IComponent Cluster(params IComponent[] buttons) => new El(Tag.Div, buttons).Class("cluster");

    /// <summary>A sentence that says the list is empty (not a help line: it stands where the rows would).</summary>
    public static IComponent Empty(string key) => new El(Tag.P, new T(key)).Class("muted");

    public static IComponent Tip(string id, string key) => Todo.Components.Tip.Alone(id, key);

    public static IComponent Post(string action, string labelKey, ButtonKind kind, string icon, params (string, string)[] fields) =>
        new PostButton(GoogleProvider.ReturnPath, labelKey) { Kind = kind, Mini = false, IconName = icon, Fields = [("do", action), .. fields] };

    public static IComponent Section(string id, string titleKey, params IComponent[] body) =>
        new El(Tag.Section, [new El(Tag.H2, new T(titleKey)).Class("ct").Set(Attr.Id, id), .. body]).Class("card").Class("pad").Class("stack").Set(Attr.AriaLabelledBy, id);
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
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Set(Attr.AriaLabelledBy, "g-conn");
        h.Open(Tag.H2); h.Class("ct"u8); h.Set(Attr.Id, "g-conn"); h.T("google.conn"); h.Close(Tag.H2);
        if (card.FlowWaiting)
            new Notice("ok", new El(Tag.B, new T("google.finish.title")), new Text(" "), new T("google.finish.text"), GBits.Cluster(GBits.Post("finish", "google.finish.go", ButtonKind.Primary, Ic.Check))).Write(ref h);
        if (!card.Configured) new Notice("", new T("google.unset")).Write(ref h);
        else if (card.Status == "none" && !card.FlowWaiting) new Notice("accent", new El(Tag.B, new T("google.none.title")), new Text(" "), new T("google.none.text"), ConnectCluster("google.connect")).Write(ref h);
        else if (card.Status == "needs_reconnect") new Notice("warn", new El(Tag.B, new T("google.again.title")), new Text(" "), new T("google.again.text"), ConnectCluster("google.again.go")).Write(ref h);
        else if (card.Status == "connected") Connected(ref h);
        Todo.Components.Tip.Alone("conn-tip", "google.conn.hint", new LinkButton("/privacy", "google.privacy", ButtonKind.Quiet)).Write(ref h);
        h.Close(Tag.Section);
    }

    // the connect is a form of its own door (the session's token and the own origin are checked there)
    private static IComponent ConnectCluster(string label) =>
        GBits.Cluster(new Form(OutsidePaths.Connect(GoogleProvider.Name), new Button(label, ButtonKind.Primary) { IconName = "cloud" }) { Layout = "" });

    private void Connected(ref Html h)
    {
        h.Open(Tag.Div); h.Class("list"u8);
        GBits.RowStart(ref h, Tag.Div, "cloud");
        GBits.TextStart(ref h);
        GBits.Line(ref h, "rn", "google.connected");
        h.Open(Tag.Span); h.Class("rm"u8);
        if (card.LastSyncAt is { } last) { h.T("google.last_sync"); h.Text(" "); h.Ago(last); } else h.T("google.not_yet");
        if (card.NextSyncAt is { } next)
        {
            h.Text(" · ");
            if (next > h.Context.Now) { h.T("google.next_sync"); h.Text(" "); h.Ago(next); } else h.T("google.next_due");
        }
        h.Close(Tag.Span);
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("row-end"u8); GBits.BadgeWith(ref h, "google.badge.connected", "ok", null); h.Close(Tag.Span);
        h.Close(Tag.Div); h.Close(Tag.Div);
        // Google was busy or could not be reached: the sync tries again by itself (the class of the last error is kept, never Google's own words)
        if (card.LastError is { Length: > 0 } && card.NextSyncAt is { } retry && retry > h.Context.Now)
            new Notice("", new T("google.busy"), new Text(" "), new T("google.busy_next"), new Text(" "), new AgoOf(retry)).Write(ref h);
        // "connect again" while connected: a fresh grant for the SAME account keeps every list, link and pair (FinishGoogle: only another account drops them)
        GBits.Cluster(GBits.Post("sync", "google.sync", ButtonKind.Tonal, Ic.Refresh),
            new Form(OutsidePaths.Connect(GoogleProvider.Name), new Button("google.again.go", ButtonKind.Quiet) { IconName = "cloud" }) { Layout = "" },
            new LinkButton(GoogleProvider.ReturnPath + "/disconnect", "google.disconnect", ButtonKind.QuietDanger) { IconName = "power", Dialog = true }).Write(ref h);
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
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Set(Attr.AriaLabelledBy, "g-lists");
        h.Open(Tag.H2); h.Class("ct"u8); h.Set(Attr.Id, "g-lists"); h.T("google.lists"); h.Close(Tag.H2);
        h.Open(Tag.Ul); h.Class("list"u8);
        var any = false;
        foreach (var l in card.Lists)
        {
            if (l.State == "gone" && !l.Chosen) continue;            // a list Google no longer has and that was never linked: nothing to show
            any = true;
            GBits.RowStart(ref h, Tag.Li, Ic.List);
            GBits.TextStart(ref h);
            h.Open(Tag.Span); h.Class("rn"u8); h.Text(l.Title); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("rm"u8);
            if (l.Chosen)
            {
                h.T("google.list.area", "name", l.AreaName ?? "");
                h.Text(" · "); h.Plural("google.tasks", l.Tasks);
                if (l.SyncedAt is { } at) { h.Text(" · "); h.T("google.last_read"); h.Text(" "); h.Ago(at); }
            }
            else h.T("google.not_synced");
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("row-end"u8);
            if (l.Chosen)
            {
                if (l.State == "gone") GBits.BadgeWith(ref h, "google.badge.gone", "gone", Ic.Alert);
                else if (l.State == "catching_up") GBits.BadgeWith(ref h, "google.badge.reading", "wait", Ic.Clock);
                else GBits.BadgeWith(ref h, "google.badge.in_step", "ok", Ic.Check);
                PostButton.Write(ref h, GoogleProvider.ReturnPath, "google.unlink", ButtonKind.Quiet, null, false, ("do", "unlink"), ("list", l.Id.ToString("D")));
            }
            else
            {
                h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.SetUrl(Attr.Href, GoogleProvider.ReturnPath + "?link=", l.Id, "#g-link"); h.T("google.link"); h.Close(Tag.A);
            }
            h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        if (!any) GBits.Empty("google.lists.empty").Write(ref h);
        foreach (var l in card.Lists)
        {
            if (l.State == "catching_up" && l.Chosen) new Notice("warn", new El(Tag.B, new Say("google.big.title", ("title", l.Title))), new Text(" "), new T("google.big.text")).Write(ref h);
            else if (l.State == "gone" && l.Chosen) new Notice("warn", new El(Tag.B, new Say("google.gone.title", ("title", l.Title))), new Text(" "), new T("google.gone.text")).Write(ref h);
        }
        GBits.Tip("lists-tip", "google.lists.hint").Write(ref h);
        GBits.Cluster(GBits.Post("refresh", "google.refresh", ButtonKind.Tonal, Ic.Refresh)).Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>How the sync behaves, as it is built: ticks go both ways, a task deleted in Google removes the item here (hidden, with Undo), and what a chore does. These are not switches: there is nothing to switch (docs/GOOGLE-SYNC.md, section 2).</summary>
internal sealed class Behaviour : IComponent
{
    public void Write(ref Html h)
    {
        GBits.Section("g-how", "google.how",
            new Rows(), new Notice("", new T("google.chore"))).Write(ref h);
    }

    private sealed class Rows : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("list"u8);
            Row(ref h, "google.how.ticks", "google.how.ticks_text");
            Row(ref h, "google.how.deleted", "google.how.deleted_text");
            h.Close(Tag.Ul);
        }

        private static void Row(ref Html h, string title, string text)
        {
            GBits.RowStart(ref h, Tag.Li, Ic.CheckCircle);
            GBits.TextStart(ref h); GBits.Line(ref h, "rn", title); GBits.Line(ref h, "rm", text); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
    }
}

/// <summary>The items removed because Google deleted their task, each with "Undo" for 30 days.</summary>
internal sealed class Removed(RemovedView[] rows) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Set(Attr.AriaLabelledBy, "g-removed");
        h.Open(Tag.H2); h.Class("ct"u8); h.Set(Attr.Id, "g-removed"); h.T("google.removed"); h.Close(Tag.H2);
        h.Open(Tag.Ul); h.Class("list"u8);
        foreach (var r in rows)
        {
            GBits.RowStart(ref h, Tag.Li, Ic.Trash);
            GBits.TextStart(ref h);
            h.Open(Tag.Span); h.Class("rn"u8); h.Text(r.Title); h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("rm"u8);
            h.T("google.removed_at"); h.Text(" "); h.Ago(r.At);
            var left = Math.Max(1, 30 - (int)(h.Context.Now - r.At).TotalDays);
            h.Text(" · "); h.Plural("google.restore_days", left);
            h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("row-end"u8);
            PostButton.Write(ref h, GoogleProvider.ReturnPath, "common.undo", ButtonKind.Tonal, null, false, ("do", "restore"), ("item", r.ItemId.ToString("D")));
            h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Section);
    }
}

/// <summary>The newest events of the sync: a short line each, never the text of a task. The words come from the kind of the event, in the person's language.</summary>
internal sealed class Events(SyncLine[] lines) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8); h.Set(Attr.AriaLabelledBy, "g-log");
        h.Open(Tag.H2); h.Class("ct"u8); h.Set(Attr.Id, "g-log"); h.T("google.events"); h.Close(Tag.H2);
        h.Open(Tag.Ul); h.Class("list"u8);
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
            GBits.RowStart(ref h, Tag.Li, icon);
            GBits.TextStart(ref h);
            GBits.Line(ref h, "rn", "google.ev." + badge);
            h.Open(Tag.Span); h.Class("rm"u8); h.T("google.ev." + badge + "_text"); h.Text(" · "); h.Stamp(l.At); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Open(Tag.Span); h.Class("row-end"u8); GBits.BadgeWith(ref h, "google.ev." + badge + "_badge", kind, null); h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        GBits.Tip("events-tip", "google.events.hint").Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>What is known of the stored client: its id shortened, "stored, encrypted" for the secret (which is never read back), and whether the file's return addresses hold this Todo's own callback.</summary>
internal sealed class ClientValues(GoogleClientView client, string callback, string origin) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("block"u8); h.Class("vals"u8);
        Row(ref h, "google.client_id", null, client.ClientIdShort, null, null, null);
        Row(ref h, "google.client_secret", "google.secret_never", null, "google.secret_stored", "ok", null);
        if (client.RedirectUris.Length == 0) Row(ref h, "google.return", "google.return_unknown", null, null, null, null);
        else
        {
            var match = ClientFile.HoldsCallback(client.RedirectUris, callback);
            Row(ref h, "google.return", null, callback, match ? "google.return_ok" : "google.return_bad", match ? "ok" : "gone", match ? Ic.Check : Ic.Alert);
        }
        h.Close(Tag.Div);
        if (client.RedirectUris.Length > 0 && !ClientFile.HoldsCallback(client.RedirectUris, callback))
        {
            var listed = string.Join(", ", client.RedirectUris.Take(3)) + (client.RedirectUris.Length > 3 ? " …" : "");
            new Notice("warn", new El(Tag.B, new T("google.mismatch.title")), new Text(" "), new Say("google.mismatch.text", ("listed", listed), ("origin", origin))).Write(ref h);
        }
    }

    private static void Row(ref Html h, string titleKey, string? noteKey, string? value, string? badgeKey, string? badgeKind, string? icon)
    {
        h.Open(Tag.Div); h.Class("row"u8);
        GBits.TextStart(ref h);
        GBits.Line(ref h, "rn", titleKey);
        h.Open(Tag.Span); h.Class("rm"u8); if (noteKey is not null) h.T(noteKey); else h.Text(value ?? ""); h.Close(Tag.Span);
        h.Close(Tag.Span);
        if (badgeKey is not null) { h.Open(Tag.Span); h.Class("row-end"u8); GBits.BadgeWith(ref h, badgeKey, badgeKind ?? "", icon); h.Close(Tag.Span); }
        h.Close(Tag.Div);
    }
}
