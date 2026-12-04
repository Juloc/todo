using System.Text.Json;

namespace Todo.Google;

/// <summary>What Google's client file holds that Todo uses: the id, the secret and the return addresses. The secret never leaves the server again.</summary>
public sealed record ClientFileContent(string ClientId, string ClientSecret, string[] RedirectUris);

/// <summary>
/// Reads the file an administrator downloads for a web client in the Google console ("Download JSON"): <c>{"web": {"client_id", "client_secret", "redirect_uris", ...}}</c>.
/// Strict on purpose: at most 16 KB, plain JSON of shallow depth with no comments or trailing commas, and ONLY the three fields are read (nothing else of the file is kept or looked at).
/// A failure is a short code (<c>google.file_*</c>) with a text of its own; the content is never put in a message.
/// </summary>
public static class ClientFile
{
    public const int MaxBytes = 16 * 1024;

    private const int MaxUris = 20, MaxUriLength = 300;

    private static readonly JsonDocumentOptions Strict = new() { MaxDepth = 8, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };

    /// <summary>The checks that need no content: a name that ends in <c>.json</c>, and at most <see cref="MaxBytes"/>.</summary>
    public static string? RefuseName(string? fileName) =>
        fileName is { Length: > 0 and <= 255 } && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? null : "google.file_type";

    public static (ClientFileContent? Content, string? Error) Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return (null, "google.file_missing");
        if (bytes.Length > MaxBytes) return (null, "google.file_too_big");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(bytes.ToArray(), Strict); }
        catch (JsonException) { return (null, "google.file_json"); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, "google.file_json");
            // the console also offers "installed" (desktop) clients; Todo is a web server, so only "web" is taken
            if (!doc.RootElement.TryGetProperty("web", out var web) || web.ValueKind != JsonValueKind.Object) return (null, "google.file_fields");
            var id = Text(web, "client_id");
            var secret = Text(web, "client_secret");
            if (id is null || secret is null) return (null, "google.file_fields");
            var uris = new List<string>();
            if (web.TryGetProperty("redirect_uris", out var list))
            {
                if (list.ValueKind != JsonValueKind.Array) return (null, "google.file_fields");
                foreach (var u in list.EnumerateArray())
                {
                    if (u.ValueKind != JsonValueKind.String || u.GetString() is not { Length: > 0 and <= MaxUriLength } s || s.Any(char.IsControl) || s.Any(char.IsWhiteSpace) || !IsReturnAddress(s)) return (null, "google.file_fields");
                    if (uris.Count >= MaxUris) return (null, "google.file_fields");
                    uris.Add(s);
                }
            }
            return (new ClientFileContent(id, secret, [.. uris]), null);
        }
    }

    /// <summary>An absolute https address, or http for this machine only (what Google itself accepts for a web client).</summary>
    private static bool IsReturnAddress(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && u.UserInfo.Length == 0 && u.Host.Length > 0
        && (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && (u.IsLoopback || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))));

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 200 } s && !s.Any(char.IsWhiteSpace) && !s.Any(char.IsControl) ? s : null;

    /// <summary>Does the list hold Todo's own callback address (compared as written, scheme and host without regard to case, no trailing slash)?</summary>
    public static bool HoldsCallback(IEnumerable<string> uris, string callback) =>
        uris.Any(u => string.Equals(u.TrimEnd('/'), callback.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    /// <summary>The id for the page: the head and the tail, so it can be recognised and not copied (<c>4821…6f3q.apps.googleusercontent.com</c>).</summary>
    public static string Shorten(string clientId)
    {
        const string Tail = ".apps.googleusercontent.com";
        var core = clientId.EndsWith(Tail, StringComparison.Ordinal) ? clientId[..^Tail.Length] : clientId;
        var suffix = core.Length == clientId.Length ? "" : Tail;
        return core.Length <= 10 ? clientId : core[..4] + "…" + core[^4..] + suffix;
    }
}
