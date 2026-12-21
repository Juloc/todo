using Base.Accounts;
using Base.Core;
using Base.Ui;
using Base.Web;
using Todo.Google;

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

/// <summary>The small question before disconnecting Google (decision 485): it names what is disconnected; the answer is a post to the Google page. It opens as a dialog over that page.</summary>
[Page(GoogleProvider.ReturnPath + "/disconnect", "items.read")]
public sealed class GoogleDisconnectPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) =>
        page.TitleOf(GoogleProvider.ProductName).AddDialog(new Confirm("google.disconnect_title", "google.disconnect_text", null, null, "google.disconnect", GoogleProvider.ReturnPath, GoogleProvider.ReturnPath)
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
