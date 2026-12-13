using Base.Web;

namespace Todo.Google;

/// <summary>
/// Google as the base's outside provider for Todo (base decision 367, docs/GOOGLE-SYNC.md): the addresses, the offline access and the consent are the base's configuration (<see cref="OutsideProviders.Google"/>); Todo adds the one scope
/// (Tasks, read and write), where the person lands again (the Google page of Settings), the permission to connect (a person who may change items: the sync sends them out), and the hook that tells which account a grant is for.
/// </summary>
public static class GoogleProvider
{
    /// <summary>The provider's name in the base's paths and tables: <c>/outside/google/connect</c>, <c>outside_accounts.provider</c>.</summary>
    public const string Name = OutsideProviders.GoogleName;

    /// <summary>Where the person lands after Google sends the browser back (with <c>?outside=google&amp;result=ready|denied|failed|noclient</c>).</summary>
    public const string ReturnPath = "/settings/google";

    /// <summary>What a question names when it asks about this link (a brand, the same in every language).</summary>
    public const string ProductName = "Google Tasks";

    /// <summary>
    /// The account hook: Google's Tasks scope gives no e-mail, so the account is told by the id of its default task list, the same for the same account every time. It asks Google through the base's own client of the network (no redirect, a time limit);
    /// an answer that is not a list makes the account "unknown" and nothing is kept.
    /// </summary>
    public static OutsideProvider Of(GoogleUrls urls) =>
        OutsideProviders.Google([GoogleScopes.Tasks], ReturnPath,
            async (r, ct) => await new GoogleClient(r.Http, urls).DefaultListIdAsync(r.AccessToken, ct) is { } id ? new OutsideIdentity(id) : null,
            permission: "items.write");
}
