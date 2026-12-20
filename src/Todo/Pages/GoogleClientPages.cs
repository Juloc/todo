using Base.Accounts;
using Base.Core;
using Base.Ui;
using Base.Web;
using Todo.Google;

namespace Todo.Pages;

/// <summary>
/// The upload of Google's client file (the form of the page's "Set up Google" card, a <see cref="FileDrop"/>): administrators only (the page's permission, and the service asks again), through the base's form rules (the own origin and the
/// session's token come first). The file is read here only as far as the cap allows, decoded as strict UTF-8 and handed to <see cref="SaveGoogleClientFile"/>, which parses it with strict limits. Nothing of the file is ever sent back:
/// a failure leads to the card with a code that has a text. A step-up is not repeated for an upload (the file is not kept).
/// </summary>
[Page(GoogleProvider.ReturnPath + "/client", BasePermissions.Settings, PostOnly = true, MaxBody = 64 * 1024)]
public sealed class GoogleClientUploadPage(SaveGoogleClientFile save) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    /// <summary>Where a refusal leads: the card (as ever), or the guide page when the upload came from it (<c>?from=guide</c>, with the step's key when the guide was opened by the guided setup).</summary>
    private static PageResult Back(PageContext c, string code) =>
        FromGuide(c) ? PageResult.Redirect(GoogleSetup.GuidePath + "?google_error=" + code + (SetupFrame.From(c) is { } key ? "&" + SetupFrame.Param + "=" + Uri.EscapeDataString(key) : ""))
            : PageResult.Redirect(GoogleProvider.ReturnPath + "?google_error=" + code + "#g-admin");

    private static bool FromGuide(PageContext c) => c.Query("from") == "guide";

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var files = c.Request.Form.Files;
        if (files.Count != 1 || files[0].Length == 0) return Back(c, "google.file_missing");
        var file = files[0];
        if (ClientFile.RefuseName(file.FileName) is { } type) return Back(c, type);
        if (file.Length > ClientFile.MaxBytes) return Back(c, "google.file_too_big");

        string text;
        try
        {
            await using var stream = file.OpenReadStream();
            var buffer = new byte[ClientFile.MaxBytes + 1];
            var n = 0;
            while (n < buffer.Length && await stream.ReadAsync(buffer.AsMemory(n), c.Ct) is > 0 and var got) n += got;
            if (n > ClientFile.MaxBytes) return Back(c, "google.file_too_big");
            text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer, 0, n);
        }
        catch (System.Text.DecoderFallbackException) { return Back(c, "google.file_json"); }

        var result = await c.Run(save, new ClientFileInput(file.FileName, text));
        if (result.Ok)
        {
            if (FromGuide(c) && SetupFrame.From(c) is { } step) return PageResult.Redirect(SetupFrame.AfterStep(step));
            return PageResult.Redirect(GoogleProvider.ReturnPath + "#g-admin", "hint.google_client_saved");
        }
        return Back(c, GooglePage.Known(result.Error!.Code) ? result.Error.Code : "other");
    }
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
