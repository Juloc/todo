using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Todo.Google;
using Todo.Services;

namespace Todo.Pages;

/// <summary>The old address of To-Do's own guide: the guide is the base's now (<see cref="OutsidePaths.Guide"/>), so a bookmark and a stored setup link keep working. The guided setup's key rides along.</summary>
[Page(GoogleSetup.GuidePath, BasePermissions.Settings)]
public sealed class GoogleSetupMovedPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect(OutsidePaths.Guide(GoogleProvider.Name) + (SetupFrame.From(c) is { } key ? "?" + SetupFrame.Param + "=" + Uri.EscapeDataString(key) : ""));
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}

/// <summary>
/// The small question before disconnecting Google (decision 485): it names what is disconnected; the answer is a post to the Google page. It opens as a dialog over that page. With the hub's client a disconnect only forgets the account here and takes
/// nothing back at Google (base decision 892), so the question says that instead.
/// </summary>
[Page(GoogleProvider.ReturnPath + "/disconnect", "items.read")]
public sealed class GoogleDisconnectPage(ReadGoogleCard read) : Page
{
    private bool _hub;

    public override async ValueTask Load(PageContext c)
    {
        var card = await c.Run(read, new None());
        if (!card.Ok) { c.Fail(card.Error!); return; }
        _hub = card.Value.HubClient;
    }

    public override void Define(PageBody page) =>
        page.TitleOf(GoogleProvider.ProductName).AddDialog(new Confirm("google.disconnect_title", _hub ? "google.disconnect_text_hub" : "google.disconnect_text", null, null, "google.disconnect", GoogleProvider.ReturnPath, GoogleProvider.ReturnPath)
        { IconName = "power", Fields = [("do", "disconnect")], TitleValues = [("name", GoogleProvider.ProductName)] });
}

/// <summary>The small question before removing the Google set-up (decision 485): administrators only; it names what goes. The answer is a post to the Google page.</summary>
[Page(GoogleProvider.ReturnPath + "/remove", "items.read")]
public sealed class GoogleRemovePage : Page
{
    public override ValueTask Load(PageContext c)
    {
        if (!c.Allows(BasePermissions.Settings)) c.Fail(Error.Forbidden());
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) =>
        page.TitleOf(GoogleProvider.ProductName).AddDialog(new Confirm("google.remove_title", "google.remove_text", null, null, "google.remove", GoogleProvider.ReturnPath, GoogleProvider.ReturnPath + "#g-admin")
        { IconName = Ic.Trash, Fields = [("do", "client_remove")], TitleValues = [("name", GoogleProvider.ProductName)] });
}
