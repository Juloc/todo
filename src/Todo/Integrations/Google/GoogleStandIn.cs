using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Todo.Google;

/// <summary>
/// The switch and the guard of the stand-in for Google (docs/GOOGLE-SYNC.md, section 4). It is on only when the environment variable <c>TODO_GOOGLE_STANDIN=1</c> is set AND the environment is
/// <c>Development</c>; only the local Compose file for development and the tests set it, never <c>docker-compose.yml</c> (a test reads that file). It breaks OPS-03 ("from outside an app reads only BASE_*")
/// on purpose, as <c>BASE_UI_DIR</c> does for development. With it on, only a client whose id starts with <c>standin-</c> is taken, and the start stops when a real client is stored.
/// </summary>
public sealed class GoogleStandInGuard(bool on)
{
    public const string Variable = "TODO_GOOGLE_STANDIN";

    public bool On => on;

    public static bool Enabled(IConfiguration config, IHostEnvironment env) => config[Variable] == "1" && env.IsDevelopment();

    /// <summary>A real client is refused while the stand-in is on: a real secret must never be sent to a made-up server.</summary>
    public bool Refuses(string clientId) => on && !clientId.StartsWith("standin-", StringComparison.Ordinal);
}

/// <summary>A task of the stand-in, as Google keeps it.</summary>
public sealed class StandTask
{
    public string Id = "", Title = "", Notes = "", Status = "needsAction";
    public string? Due, Parent;
    public DateTimeOffset? Completed;
    public DateTimeOffset Updated;
    public bool Deleted, Hidden, Broken;                                   // Broken: the stand-in sends it without the fields a task needs (a task that cannot be read)
}

public sealed class StandList { public string Id = "", Title = ""; public List<StandTask> Tasks = []; }

public sealed record StandCall(string Method, string Path);

/// <summary>
/// What the stand-in remembers: accounts with lists and tasks, the codes and tokens it handed out, and every call it received (at most 2000, newest kept). Tests read and change it directly, as the
/// person would in Google's app. Its clock is its own: every change moves <c>updated</c> forward by at least a millisecond.
/// </summary>
public sealed class StandInState
{
    public readonly object Gate = new();
    public Dictionary<string, List<StandList>> Accounts { get; } = [];
    public Dictionary<string, (string Account, string Challenge, string Redirect)> Codes { get; } = [];
    public Dictionary<string, string> Access { get; } = [];                 // access token -> account
    public Dictionary<string, string> Refresh { get; } = [];                // refresh token -> account
    public HashSet<string> Revoked { get; } = [];
    public List<StandCall> Calls { get; } = [];
    public string Account { get; set; } = "account-1";                    // the account the next consent signs in
    public string GrantedScope { get; set; } = GoogleScopes.Tasks;
    public Action? OnInsert { get; set; }                                  // a test's hook: runs after a task was made and before the answer goes out (something changes while the call is out)
    public int? FailRevoke { get; set; }                                    // the next revoke answers with this status, once
    public string? FailNext { get; set; }                                   // "429", "500" or "403": the next task call answers so, once
    private DateTimeOffset _last = DateTimeOffset.MinValue;
    private int _n;

    public DateTimeOffset Now()
    {
        lock (Gate)
        {
            var now = TimeProvider.System.GetUtcNow();
            _last = now > _last ? now : _last.AddMilliseconds(1);
            return _last;
        }
    }

    public string NewId(string prefix) => prefix + Interlocked.Increment(ref _n).ToString(CultureInfo.InvariantCulture) + RandomNumberGenerator.GetHexString(6).ToLowerInvariant();

    public StandList List(string account, string title)
    {
        lock (Gate)
        {
            if (!Accounts.TryGetValue(account, out var lists)) Accounts[account] = lists = [];
            var l = lists.FirstOrDefault(x => x.Title == title);
            if (l is null) { l = new StandList { Id = account + "-list-" + (lists.Count + 1), Title = title }; lists.Add(l); }
            return l;
        }
    }

    public StandTask Add(StandList list, string title, string? due = null, bool completed = false, string? parent = null, string notes = "")
    {
        lock (Gate)
        {
            var t = new StandTask { Id = NewId("task"), Title = title, Due = due, Notes = notes, Parent = parent, Updated = Now() };
            if (completed) { t.Status = "completed"; t.Completed = t.Updated; }
            list.Tasks.Add(t);
            return t;
        }
    }

    public void Touch(StandTask t) { lock (Gate) t.Updated = Now(); }

    public int Writes() { lock (Gate) return Calls.Count(c => c.Method is "POST" or "PATCH" or "DELETE" && c.Path.Contains("/tasks")); }
}

/// <summary>
/// The stand-in for Google: the consent page (it approves at once and goes back), the token and revoke doors and the Tasks API, all in memory, so tests and local runs need no Google account.
/// Mapped only while <see cref="GoogleStandInGuard.On"/>. It answers 404 under any host name but <c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c> or <c>*.localhost</c>.
/// </summary>
internal static class GoogleStandIn
{
    public static void MapGoogleStandIn(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/standin/google").ExcludeFromDescription();
        // the host name is not trusted alone: the connection itself must come from this machine (a test server has no address and counts as local)
        g.AddEndpointFilter(async (ctx, next) => LocalHost(ctx.HttpContext.Request.Host.Host) && LoopbackPeer(ctx.HttpContext) ? await next(ctx) : Results.NotFound());

        g.MapGet("/auth", (HttpContext ctx, StandInState s) =>
        {
            var q = ctx.Request.Query;
            var redirect = q["redirect_uri"].ToString();
            // only the app's own return address: the stand-in is not an open redirect
            if (!Uri.TryCreate(redirect, UriKind.Absolute, out var uri) || uri.AbsolutePath != GoogleDoors.Callback || !string.Equals(uri.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)) return Results.BadRequest();
            if (q["code_challenge_method"] != "S256" || q["code_challenge"].ToString().Length == 0) return Results.BadRequest();
            string code;
            lock (s.Gate) { code = s.NewId("code"); s.Codes[code] = (s.Account, q["code_challenge"].ToString(), redirect); }
            return Results.Redirect($"{redirect}?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(q["state"].ToString())}");
        });

        g.MapPost("/token", async (HttpContext ctx, StandInState s) =>
        {
            var f = await ctx.Request.ReadFormAsync();
            if (!f["client_id"].ToString().StartsWith("standin-", StringComparison.Ordinal) || f["client_secret"] != "standin-secret") return Json(401, new JsonObject { ["error"] = "invalid_client" });
            lock (s.Gate)
            {
                string account;
                string? refresh = null;
                if (f["grant_type"] == "authorization_code")
                {
                    if (!s.Codes.Remove(f["code"].ToString(), out var c) || c.Redirect != f["redirect_uri"].ToString()
                        || Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(f["code_verifier"].ToString()))).TrimEnd('=').Replace('+', '-').Replace('/', '_') != c.Challenge)
                        return Json(400, new JsonObject { ["error"] = "invalid_grant" });
                    account = c.Account;
                    refresh = "standin-refresh-" + s.NewId("r");
                    s.Refresh[refresh] = account;
                }
                else if (f["grant_type"] == "refresh_token" && s.Refresh.TryGetValue(f["refresh_token"].ToString(), out var a) && !s.Revoked.Contains(f["refresh_token"].ToString())) account = a;
                else return Json(400, new JsonObject { ["error"] = "invalid_grant" });
                var access = "standin-access-" + s.NewId("a");
                s.Access[access] = account;
                var body = new JsonObject { ["access_token"] = access, ["expires_in"] = 3600, ["scope"] = s.GrantedScope, ["token_type"] = "Bearer" };
                if (refresh is not null) body["refresh_token"] = refresh;
                return Json(200, body);
            }
        });

        g.MapPost("/revoke", async (HttpContext ctx, StandInState s) =>
        {
            var token = (await ctx.Request.ReadFormAsync())["token"].ToString();
            lock (s.Gate)
            {
                if (s.FailRevoke is { } status) { s.FailRevoke = null; return Results.StatusCode(status); }
                if (!s.Refresh.ContainsKey(token) && !s.Access.ContainsKey(token)) return Results.BadRequest();       // an invalid token: Google says 400
                s.Revoked.Add(token);
                // revoking by grant: the refresh token and every access token of that account's grant die together
                if (s.Refresh.TryGetValue(token, out var account) || s.Access.TryGetValue(token, out account))
                    foreach (var k in s.Refresh.Where(k => k.Value == account).Select(k => k.Key).Concat(s.Access.Where(k => k.Value == account).Select(k => k.Key))) s.Revoked.Add(k);
            }
            return Results.Ok();
        });

        var api = g.MapGroup("/tasks/v1");
        api.AddEndpointFilter(async (ctx, next) =>
        {
            var s = ctx.HttpContext.RequestServices.GetRequiredService<StandInState>();
            var bearer = ctx.HttpContext.Request.Headers.Authorization.ToString();
            lock (s.Gate)
            {
                s.Calls.Add(new(ctx.HttpContext.Request.Method, ctx.HttpContext.Request.Path.Value + ctx.HttpContext.Request.QueryString.Value));
                if (s.Calls.Count > 2000) s.Calls.RemoveRange(0, s.Calls.Count - 2000);
                var token = bearer.StartsWith("Bearer ", StringComparison.Ordinal) ? bearer[7..] : "";
                if (!s.Access.ContainsKey(token) || s.Revoked.Contains(token)) return Json(401, new JsonObject { ["error"] = new JsonObject { ["code"] = 401 } });
                ctx.HttpContext.Items["account"] = s.Access[token];
                if (s.FailNext is { } fail)
                {
                    s.FailNext = null;
                    return Json(int.Parse(fail, CultureInfo.InvariantCulture), new JsonObject { ["error"] = new JsonObject { ["code"] = int.Parse(fail, CultureInfo.InvariantCulture), ["errors"] = new JsonArray(new JsonObject { ["reason"] = fail == "429" ? "rateLimitExceeded" : "backendError" }) } });
                }
            }
            return await next(ctx);
        });

        api.MapGet("/users/@me/lists", (HttpContext ctx, StandInState s) =>
        {
            lock (s.Gate)
                return Json(200, new JsonObject { ["items"] = new JsonArray(Lists(ctx, s).Select(l => (JsonNode)new JsonObject { ["id"] = l.Id, ["title"] = l.Title }).ToArray()) });
        });
        api.MapGet("/users/@me/lists/@default", (HttpContext ctx, StandInState s) =>
        {
            lock (s.Gate) return Lists(ctx, s).FirstOrDefault() is { } l ? Json(200, new JsonObject { ["id"] = l.Id, ["title"] = l.Title }) : Json(404, new JsonObject());
        });
        api.MapGet("/lists/{list}/tasks", (HttpContext ctx, StandInState s, string list) =>
        {
            lock (s.Gate)
            {
                if (Find(ctx, s, list) is not { } l) return Json(404, new JsonObject());
                var q = ctx.Request.Query;
                var showDeleted = q["showDeleted"] == "true"; var showHidden = q["showHidden"] == "true"; var showCompleted = q["showCompleted"] != "false";
                DateTimeOffset? min = DateTimeOffset.TryParse(q["updatedMin"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var m) ? m : null;
                var rows = l.Tasks.Where(t => (showDeleted || !t.Deleted) && (showHidden || !t.Hidden) && (showCompleted || t.Status != "completed") && (min is null || t.Updated >= min)).OrderBy(t => t.Updated).ToList();
                var size = int.TryParse(q["maxResults"], out var mr) ? Math.Clamp(mr, 1, 100) : 20;
                var start = int.TryParse(q["pageToken"], out var pt) ? pt : 0;
                var page = rows.Skip(start).Take(size).ToList();
                var body = new JsonObject { ["items"] = new JsonArray(page.Select(t => (JsonNode)Show(t)).ToArray()) };
                if (start + size < rows.Count) body["nextPageToken"] = (start + size).ToString(CultureInfo.InvariantCulture);
                return Json(200, body);
            }
        });
        api.MapPost("/lists/{list}/tasks", async (HttpContext ctx, StandInState s, string list) =>
        {
            var body = JsonNode.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync())?.AsObject() ?? new JsonObject();
            JsonObject made;
            lock (s.Gate)
            {
                if (Find(ctx, s, list) is not { } l) return Json(404, new JsonObject());
                var t = s.Add(l, body["title"]?.GetValue<string>() ?? "", Due(body), body["status"]?.GetValue<string>() == "completed", ctx.Request.Query["parent"] is { Count: > 0 } p ? p.ToString() : null, body["notes"]?.GetValue<string>() ?? "");
                made = Show(t);
            }
            var hook = s.OnInsert;
            s.OnInsert = null;
            hook?.Invoke();
            return Json(200, made);
        });
        api.MapMethods("/lists/{list}/tasks/{task}", ["PATCH"], async (HttpContext ctx, StandInState s, string list, string task) =>
        {
            var body = JsonNode.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync())?.AsObject() ?? new JsonObject();
            lock (s.Gate)
            {
                if (Find(ctx, s, list)?.Tasks.FirstOrDefault(t => t.Id == task && !t.Deleted) is not { } t) return Json(404, new JsonObject());
                if (body.ContainsKey("title")) t.Title = body["title"]?.GetValue<string>() ?? "";
                if (body.ContainsKey("notes")) t.Notes = body["notes"]?.GetValue<string>() ?? "";
                if (body.ContainsKey("due")) t.Due = Due(body);
                if (body.ContainsKey("status"))
                {
                    t.Status = body["status"]!.GetValue<string>();
                    t.Completed = t.Status == "completed" ? s.Now() : null;
                }
                t.Updated = s.Now();
                return Json(200, Show(t));
            }
        });
        api.MapDelete("/lists/{list}/tasks/{task}", (HttpContext ctx, StandInState s, string list, string task) =>
        {
            lock (s.Gate)
            {
                if (Find(ctx, s, list)?.Tasks.FirstOrDefault(t => t.Id == task && !t.Deleted) is not { } t) return Json(404, new JsonObject());
                t.Deleted = true; t.Updated = s.Now();
                return Results.NoContent();
            }
        });
    }

    /// <summary>The peer of the connection is this machine (a connection with no address is the in-memory test server).</summary>
    private static bool LoopbackPeer(HttpContext ctx) => ctx.Connection.RemoteIpAddress is not { } ip || System.Net.IPAddress.IsLoopback(ip) || (ip.IsIPv4MappedToIPv6 && System.Net.IPAddress.IsLoopback(ip.MapToIPv4()));

    private static bool LocalHost(string host) => host is "localhost" or "127.0.0.1" or "[::1]" or "::1" || host.EndsWith(".localhost", StringComparison.Ordinal);

    private static List<StandList> Lists(HttpContext ctx, StandInState s) => s.Accounts.GetValueOrDefault((string)ctx.Items["account"]!) ?? [];
    private static StandList? Find(HttpContext ctx, StandInState s, string id) => Lists(ctx, s).FirstOrDefault(l => l.Id == id);
    private static string? Due(JsonObject body) => body["due"] is JsonValue v ? v.GetValue<string>() : null;

    private static IResult Json(int status, JsonObject body) => Results.Text(body.ToJsonString(), "application/json", Encoding.UTF8, status);

    private static JsonObject Show(StandTask t)
    {
        if (t.Broken) return new JsonObject { ["id"] = t.Id };
        var o = new JsonObject { ["id"] = t.Id, ["title"] = t.Title, ["notes"] = t.Notes, ["status"] = t.Status, ["updated"] = t.Updated.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };
        if (t.Due is not null) o["due"] = t.Due;
        if (t.Completed is { } c) o["completed"] = c.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        if (t.Parent is not null) o["parent"] = t.Parent;
        if (t.Deleted) o["deleted"] = true;
        if (t.Hidden) o["hidden"] = true;
        return o;
    }
}
