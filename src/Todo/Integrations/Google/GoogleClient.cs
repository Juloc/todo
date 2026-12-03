using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Todo.Google;

/// <summary>Where Google's three services are. The real addresses are the defaults; the stand-in (GoogleStandIn) replaces them for tests and local runs.</summary>
public sealed record GoogleUrls(string AuthUrl, string TokenUrl, string RevokeUrl, string TasksBase)
{
    public static readonly GoogleUrls Real = new("https://accounts.google.com/o/oauth2/v2/auth", "https://oauth2.googleapis.com/token", "https://oauth2.googleapis.com/revoke", "https://tasks.googleapis.com/tasks/v1");

    public bool IsStandIn => AuthUrl.StartsWith("/standin/", StringComparison.Ordinal);

    /// <param name="origin">The address the server itself reaches the stand-in at (it runs inside the app).</param>
    public static GoogleUrls StandIn(string origin) => new("/standin/google/auth", origin + "/standin/google/token", origin + "/standin/google/revoke", origin + "/standin/google/tasks/v1");
}

/// <summary>The one scope the app asks for and nothing else (docs/GOOGLE-SYNC.md, section 0): full access to the person's tasks, because the sync writes.</summary>
public static class GoogleScopes
{
    public const string Tasks = "https://www.googleapis.com/auth/tasks";

    /// <summary>True only when what Google granted is exactly the one scope: more is refused (and revoked), less cannot write.</summary>
    public static bool IsExactlyTasks(string granted) =>
        granted.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().SequenceEqual([Tasks]);
}

public enum GoogleFailure { Auth, InvalidGrant, Forbidden, RateLimited, NotFound, Gone, Unavailable, Other }

/// <summary>A failed call, reduced to a fixed class. The text of Google's answer is never kept (it may carry names).</summary>
public sealed class GoogleException(GoogleFailure failure, string code) : Exception(code)
{
    public GoogleFailure Failure { get; } = failure;
}

public sealed record TokenResponse(string AccessToken, string? RefreshToken, int ExpiresIn, string Scope);
public sealed record GoogleListInfo(string Id, string Title);
/// <summary>Up to <see cref="GoogleClient.MaxPages"/> pages of tasks. <c>NextPageToken</c> is null when the list was read to its end; else the next run goes on with it. <c>SkippedIds</c>: tasks that could not be read (the id when there was one, never text).</summary>
public sealed record TaskPage(List<GoogleTask> Tasks, List<string?> SkippedIds, string? NextPageToken)
{
    public bool Complete => NextPageToken is null;
    public int Skipped => SkippedIds.Count;
}

/// <summary>
/// The HTTP side of Google: the only place in the app that talks to it. The task writes (<see cref="InsertTask"/>, <see cref="PatchTask"/>, <see cref="DeleteTask"/>) are <c>internal</c> and called
/// from <see cref="GoogleWriter"/> only: one write path (a test scans the sources for it). Plain HttpClient, no package.
/// </summary>
public sealed class GoogleClient(HttpClient http, GoogleUrls endpoints)
{
    public GoogleUrls Endpoints => endpoints;

    public const int PageSize = 100, MaxPages = 10, MaxBodyBytes = 8 << 20, MaxLists = 20;

    // ---------- sign-in and tokens ----------

    public string AuthorizeUrl(string clientId, string redirectUri, string state, string verifier)
    {
        var q = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirectUri, ["scope"] = GoogleScopes.Tasks,
            ["access_type"] = "offline", ["prompt"] = "consent select_account", ["include_granted_scopes"] = "false", ["state"] = state,
            ["code_challenge"] = Pkce.Challenge(verifier), ["code_challenge_method"] = "S256",
        };
        return endpoints.AuthUrl + "?" + string.Join('&', q.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value)));
    }

    public Task<TokenResponse> ExchangeCodeAsync(string clientId, string clientSecret, string code, string redirectUri, string verifier, CancellationToken ct) =>
        TokenAsync(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri, ["client_id"] = clientId, ["client_secret"] = clientSecret, ["code_verifier"] = verifier }, ct);

    public Task<TokenResponse> RefreshAsync(string clientId, string clientSecret, string refreshToken, CancellationToken ct) =>
        TokenAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId, ["client_secret"] = clientSecret }, ct);

    private async Task<TokenResponse> TokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var res = await SendAsync(new HttpRequestMessage(HttpMethod.Post, endpoints.TokenUrl) { Content = new FormUrlEncodedContent(form) }, ct);
        var body = await ReadAsync(res, ct);
        if (!res.IsSuccessStatusCode)
            throw new GoogleException(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String && e.GetString() == "invalid_grant" ? GoogleFailure.InvalidGrant : Classify(res.StatusCode, body), "token");
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("access_token", out var at) || at.GetString() is not { Length: > 0 } access) throw new GoogleException(GoogleFailure.Other, "token_shape");
        return new TokenResponse(access, body.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null,
            body.TryGetProperty("expires_in", out var ex) && ex.TryGetInt32(out var seconds) ? seconds : 3600, body.TryGetProperty("scope", out var sc) ? sc.GetString() ?? "" : "");
    }

    /// <summary>
    /// True when the token is dead at Google: it answered 2xx, or 400 (an invalid token is revoked already). False for anything else (the network, 429, 5xx): the caller keeps the token queued and tries again later.
    /// </summary>
    public async Task<bool> RevokeAsync(string token, CancellationToken ct)
    {
        try
        {
            using var res = await SendAsync(new HttpRequestMessage(HttpMethod.Post, endpoints.RevokeUrl) { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }) }, ct);
            return res.IsSuccessStatusCode || res.StatusCode == HttpStatusCode.BadRequest;
        }
        catch (GoogleException) { return false; }
    }

    // ---------- reads ----------

    /// <summary>The id of the account's default list: what recognises the account (docs/GOOGLE-SYNC.md, section 4). Null when Google does not answer it.</summary>
    public async Task<string?> DefaultListIdAsync(string token, CancellationToken ct)
    {
        try
        {
            var body = await CallAsync(HttpMethod.Get, token, "/users/@me/lists/@default?fields=id", null, ct);
            return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 and <= TaskJson.IdMax } s ? s : null;
        }
        catch (GoogleException e) when (e.Failure is GoogleFailure.NotFound or GoogleFailure.Other or GoogleFailure.Forbidden) { return null; }
    }

    public async Task<List<GoogleListInfo>> ListListsAsync(string token, CancellationToken ct)
    {
        var all = new List<GoogleListInfo>();
        string? page = null;
        var pages = 0;
        do
        {
            var body = await CallAsync(HttpMethod.Get, token, "/users/@me/lists?maxResults=100&fields=" + Uri.EscapeDataString("items(id,title),nextPageToken") + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page)), null, ct);
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var i in items.EnumerateArray())
                    if (i.ValueKind == JsonValueKind.Object && i.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 and <= TaskJson.IdMax } ident)
                        all.Add(new(ident, GoogleText.Clean(i.TryGetProperty("title", out var t) ? t.GetString() : "", 200) is { Length: > 0 } title ? title : "(no name)"));
            page = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("nextPageToken", out var np) ? np.GetString() : null;
        } while (page is not null && ++pages < MaxPages && all.Count < 100);
        return all.Take(100).ToList();
    }

    /// <summary>
    /// The tasks of a list changed since <paramref name="updatedMin"/> (all when null): completed, hidden and deleted ones too, pages of 100, at most <see cref="MaxPages"/> pages per call, starting at
    /// <paramref name="pageToken"/>. A longer list is read over several runs (the token is kept); the caller moves its cursor only when <see cref="TaskPage.Complete"/> (docs/GOOGLE-SYNC.md, section 3).
    /// </summary>
    public async Task<TaskPage> ListTasksAsync(string token, string listId, DateTimeOffset? updatedMin, string? pageToken, CancellationToken ct)
    {
        var tasks = new List<GoogleTask>();
        var skipped = new List<string?>();
        var page = pageToken;
        var pages = 0;
        do
        {
            var q = $"?maxResults={PageSize}&showCompleted=true&showHidden=true&showDeleted=true&fields={Uri.EscapeDataString(TaskJson.Fields)}"
                + (updatedMin is { } m ? "&updatedMin=" + Uri.EscapeDataString(m.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture)) : "")
                + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            var body = await CallAsync(HttpMethod.Get, token, $"/lists/{Uri.EscapeDataString(listId)}/tasks{q}", null, ct);
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var i in items.EnumerateArray())
                    if (TaskJson.TryParse(i) is { } t) tasks.Add(t);
                    else skipped.Add(i.ValueKind == JsonValueKind.Object && i.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 and <= TaskJson.IdMax } ident ? ident : null);
            page = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("nextPageToken", out var np) ? np.GetString() : null;
            pages++;
        } while (page is not null && pages < MaxPages);
        return new(tasks, skipped, page);
    }

    // ---------- writes: called from GoogleWriter only ----------

    internal async Task<GoogleTask> InsertTask(string token, string listId, JsonObject body, string? parentId, CancellationToken ct) =>
        Parsed(await CallAsync(HttpMethod.Post, token, $"/lists/{Uri.EscapeDataString(listId)}/tasks" + (parentId is null ? "" : "?parent=" + Uri.EscapeDataString(parentId)), body, ct));

    internal async Task<GoogleTask> PatchTask(string token, string listId, string taskId, JsonObject body, CancellationToken ct) =>
        Parsed(await CallAsync(HttpMethod.Patch, token, $"/lists/{Uri.EscapeDataString(listId)}/tasks/{Uri.EscapeDataString(taskId)}", body, ct));

    internal Task DeleteTask(string token, string listId, string taskId, CancellationToken ct) =>
        CallAsync(HttpMethod.Delete, token, $"/lists/{Uri.EscapeDataString(listId)}/tasks/{Uri.EscapeDataString(taskId)}", null, ct);

    private static GoogleTask Parsed(JsonElement body) => TaskJson.TryParse(body) ?? throw new GoogleException(GoogleFailure.Other, "task_shape");

    // ---------- plumbing ----------

    private async Task<JsonElement> CallAsync(HttpMethod method, string token, string path, JsonObject? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, endpoints.TasksBase + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var res = await SendAsync(req, ct);
        var json = await ReadAsync(res, ct);
        if (!res.IsSuccessStatusCode) throw new GoogleException(Classify(res.StatusCode, json), "call");
        return json;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        try { return await http.SendAsync(req, ct); }
        catch (HttpRequestException) { throw new GoogleException(GoogleFailure.Unavailable, "network"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new GoogleException(GoogleFailure.Unavailable, "timeout"); }
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage res, CancellationToken ct)
    {
        string text;
        try { await res.Content.LoadIntoBufferAsync(MaxBodyBytes, ct); text = await res.Content.ReadAsStringAsync(ct); }
        catch (HttpRequestException) { throw new GoogleException(GoogleFailure.Other, "too_large"); }
        if (string.IsNullOrWhiteSpace(text)) return default;
        try { return JsonDocument.Parse(text).RootElement.Clone(); }
        catch (JsonException) { return default; }
    }

    /// <summary>Quota answers are 429 or 403 with a rate reason; any other 403 is a refusal.</summary>
    internal static GoogleFailure Classify(HttpStatusCode status, JsonElement body)
    {
        var reason = "";
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0
            && errs[0].TryGetProperty("reason", out var r)) reason = r.GetString() ?? "";
        return (int)status switch
        {
            401 => GoogleFailure.Auth,
            403 when reason is "rateLimitExceeded" or "userRateLimitExceeded" or "quotaExceeded" => GoogleFailure.RateLimited,
            403 => GoogleFailure.Forbidden,
            429 => GoogleFailure.RateLimited,
            404 => GoogleFailure.NotFound,
            410 => GoogleFailure.Gone,
            >= 500 => GoogleFailure.Unavailable,
            _ => GoogleFailure.Other,
        };
    }
}

/// <summary>PKCE (RFC 7636): a random verifier kept in the flow row, and its S256 challenge sent to Google.</summary>
public static class Pkce
{
    public static string NewVerifier() => Base64Url(RandomNumberGenerator.GetBytes(48));

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>The one HttpClient that talks to Google, made once. A test registers its own (aimed at the in-memory server) before the app's registration, which only adds when none is there.</summary>
public sealed class GoogleHttp(HttpClient client)
{
    public HttpClient Client { get; } = client;

    public static GoogleHttp Create() => new(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(20) });
}
