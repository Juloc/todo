using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Todo.Google;

namespace Todo.Pages;

/// <summary>
/// The step-by-step guide to set Google up (the page of the guided setup's step "Set up Google Tasks", <see cref="GoogleSetup"/>): five numbered cards, each with its direct link at Google and the exact values to copy, the last one the file drop.
/// Administrators only. With the client stored it only says so. The drop posts to <see cref="GoogleClientUploadPage"/> with <c>?from=guide</c>, which leads back here on a failure and on to the next step of the setup on success.
/// </summary>
[Page(GoogleSetup.GuidePath, BasePermissions.Settings)]
public sealed class GoogleSetupPage(ReadGoogleClient readClient) : Page
{
    private const string Console = "https://console.cloud.google.com/";

    private bool _present;
    private string _callback = "";
    private string? _step;
    private string? _error;

    public override async ValueTask Load(PageContext c)
    {
        _callback = c.Origin + OutsidePaths.Callback(GoogleProvider.Name);
        _step = SetupFrame.From(c);
        var shown = c.Query("google_error");
        _error = shown is { Length: > 0 and <= 60 } && (shown == "other" || GooglePage.Known(shown)) ? shown : null;
        var client = await c.Run(readClient, new None());
        if (!client.Ok) { c.Fail(client.Error!); return; }
        _present = client.Value.Present;
    }

    public override void Define(PageBody page)
    {
        page.Title("gsetup.title").Layout("narrow stack");
        if (_present)
        {
            page.Add(new Notice("ok", new El(Tag.B, new T("gsetup.done.title")), new Text(" "), new T("gsetup.done.text")));
            page.Add(GBits.Cluster(new LinkButton(GoogleProvider.ReturnPath, "gsetup.done.go", ButtonKind.Primary)));
            return;
        }
        if (_error is not null) page.Add(new ErrorNotice(_error));
        page.Add(GBits.Section("gs-1", "gsetup.s1.title", P("gsetup.s1.text"), GBits.Cluster(Out(Console + "projectcreate", "gsetup.s1.go")), new CopyText("Todo")));
        page.Add(GBits.Section("gs-2", "gsetup.s2.title", P("gsetup.s2.text"), GBits.Cluster(Out(Console + "apis/library/tasks.googleapis.com", "gsetup.s2.go"))));
        page.Add(GBits.Section("gs-3", "gsetup.s3.title", P("gsetup.s3.text"), GBits.Cluster(Out(Console + "auth/branding", "gsetup.s3.go1"), Out(Console + "auth/audience", "gsetup.s3.go2")),
            P("gsetup.s3.why")));
        page.Add(GBits.Section("gs-4", "gsetup.s4.title", P("gsetup.s4.text"), GBits.Cluster(Out(Console + "auth/clients/create", "gsetup.s4.go")), P("gsetup.s4.redirect"), new CopyText(_callback), P("gsetup.s4.download")));
        var action = GoogleProvider.ReturnPath + "/client?from=guide" + (_step is null ? "" : "&" + SetupFrame.Param + "=" + Uri.EscapeDataString(_step));
        page.Add(GBits.Section("gs-5", "gsetup.s5.title", P("gsetup.s5.text"),
            new FileDrop(action, "file") { Accept = ".json,application/json", TitleKey = "google.drop.title", HintKey = "google.drop.hint", SubmitKey = "google.drop.send",
                Hidden = [(StepUpRule.ButtonField, "outside.client")] }));      // as the card's drop: the send button is the confirmation (decision 465)
        // opened by the guided setup: a step with its own form brings its own "Später" (the frame shows none for it); it is the frame's skip, so Google stays optional
        if (_step is not null)
            page.Add(new Form(SetupFrame.Address, new HiddenField("key", _step), new HiddenField("do", "skip"), new Button("guided.skip", ButtonKind.Quiet) { IconName = Ic.Clock }) { Layout = "cluster" });
    }

    private static IComponent P(string key) => new El(Tag.P, new T(key));

    private static IComponent Out(string href, string labelKey) => new LinkButton(href, labelKey, ButtonKind.Tonal) { NewTab = true, IconName = Ic.External };
}
