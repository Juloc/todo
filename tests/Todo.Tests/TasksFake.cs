using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Todo.Tests;

/// <summary>A task of the fake, as Google keeps it.</summary>
internal sealed class StandTask
{
    public string Id = "", Title = "", Notes = "", Status = "needsAction";
    public string? Due, Parent;
    public DateTimeOffset? Completed;
    public DateTimeOffset Updated;
    public bool Deleted, Hidden, Broken;                                   // Broken: the fake sends it without the fields a task needs (a task that cannot be read)
}

internal sealed class StandList { public string Id = "", Title = ""; public List<StandTask> Tasks = []; }

internal sealed record StandCall(string Method, string Path);

/// <summary>
/// The fake of Google's Tasks API, for the tests only (the sign-in, the tokens and the revoke are the base's stand-in, <c>OutsideStandInState</c>). It is a second small server in memory; a request whose path starts with
/// <see cref="Prefix"/> is sent to it (see <c>GoogleWorld</c>). It remembers accounts with lists and tasks and every call it received (at most 2000, newest kept). Tests read and change it directly, as the person would in Google's
/// app. Its clock is its own: every change moves <c>updated</c> forward by at least a millisecond. A bearer token is accepted when <see cref="AccountOf"/> knows it (the base's stand-in made it and has not revoked it).
/// </summary>
internal sealed class FakeTasks : IAsyncDisposable
{
    public const string Prefix = "/tasks-fake/tasks/v1";

    public readonly object Gate = new();
    public Dictionary<string, List<StandList>> Accounts { get; } = [];
    public List<StandCall> Calls { get; } = [];
    public Func<string, string?> AccountOf { get; set; } = _ => null;     // access token -> account; null: unknown or revoked
    public Action? OnInsert { get; set; }                                  // a test's hook: runs after a task was made and before the answer goes out (something changes while the call is out)
    public string? RefuseTitle { get; set; }                                // an insert or a change of the task with this title is refused (403), every time
    public string? FailNext { get; set; }                                  // "429", "500" or "403": the next task call answers so, once
    private DateTimeOffset _last = DateTimeOffset.MinValue;
    private int _n;
    private WebApplication? _app;

    public HttpMessageHandler Handler => _app!.GetTestServer().CreateHandler();

    public static async Task<FakeTasks> StartAsync()
    {
        var fake = new FakeTasks();
        var b = WebApplication.CreateSlimBuilder();
        b.WebHost.UseTestServer();
        b.Logging.ClearProviders();
        b.Services.AddSingleton(fake);
        fake._app = b.Build();
        fake._app.MapTasks();
        await fake._app.StartAsync();
        return fake;
    }

    public async ValueTask DisposeAsync() { if (_app is not null) await _app.DisposeAsync(); }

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

internal static class FakeTasksRoutes
{
    public static void MapTasks(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup(FakeTasks.Prefix);
        api.AddEndpointFilter(async (ctx, next) =>
        {
            var s = ctx.HttpContext.RequestServices.GetRequiredService<FakeTasks>();
            var bearer = ctx.HttpContext.Request.Headers.Authorization.ToString();
            lock (s.Gate)
            {
                s.Calls.Add(new(ctx.HttpContext.Request.Method, ctx.HttpContext.Request.Path.Value![FakeTasks.Prefix.Length..] + ctx.HttpContext.Request.QueryString.Value));
                if (s.Calls.Count > 2000) s.Calls.RemoveRange(0, s.Calls.Count - 2000);
                var token = bearer.StartsWith("Bearer ", StringComparison.Ordinal) ? bearer[7..] : "";
                if (s.AccountOf(token) is not { } account) return Json(401, new JsonObject { ["error"] = new JsonObject { ["code"] = 401 } });
                ctx.HttpContext.Items["account"] = account;
                if (s.FailNext is { } fail)
                {
                    s.FailNext = null;
                    return Json(int.Parse(fail, CultureInfo.InvariantCulture), new JsonObject { ["error"] = new JsonObject { ["code"] = int.Parse(fail, CultureInfo.InvariantCulture), ["errors"] = new JsonArray(new JsonObject { ["reason"] = fail == "429" ? "rateLimitExceeded" : "backendError" }) } });
                }
            }
            return await next(ctx);
        });

        api.MapGet("/users/@me/lists", (HttpContext ctx, FakeTasks s) =>
        {
            lock (s.Gate)
            {
                var all = Lists(ctx, s);
                var q = ctx.Request.Query;
                var size = int.TryParse(q["maxResults"], out var mr) ? Math.Clamp(mr, 1, 100) : 20;
                var start = int.TryParse(q["pageToken"], out var pt) ? pt : 0;
                var body = new JsonObject { ["items"] = new JsonArray(all.Skip(start).Take(size).Select(l => (JsonNode)new JsonObject { ["id"] = l.Id, ["title"] = l.Title }).ToArray()) };
                if (start + size < all.Count) body["nextPageToken"] = (start + size).ToString(CultureInfo.InvariantCulture);
                return Json(200, body);
            }
        });
        api.MapGet("/users/@me/lists/@default", (HttpContext ctx, FakeTasks s) =>
        {
            lock (s.Gate) return Lists(ctx, s).FirstOrDefault() is { } l ? Json(200, new JsonObject { ["id"] = l.Id, ["title"] = l.Title }) : Json(404, new JsonObject());
        });
        api.MapGet("/lists/{list}/tasks", (HttpContext ctx, FakeTasks s, string list) =>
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
        api.MapPost("/lists/{list}/tasks", async (HttpContext ctx, FakeTasks s, string list) =>
        {
            var body = JsonNode.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync())?.AsObject() ?? new JsonObject();
            JsonObject made;
            lock (s.Gate)
            {
                if (s.RefuseTitle is { } no && body["title"]?.GetValue<string>() == no) return Json(403, new JsonObject());
                if (Find(ctx, s, list) is not { } l) return Json(404, new JsonObject());
                var t = s.Add(l, body["title"]?.GetValue<string>() ?? "", Due(body), body["status"]?.GetValue<string>() == "completed", ctx.Request.Query["parent"] is { Count: > 0 } p ? p.ToString() : null, body["notes"]?.GetValue<string>() ?? "");
                made = Show(t);
            }
            var hook = s.OnInsert;
            s.OnInsert = null;
            hook?.Invoke();
            return Json(200, made);
        });
        api.MapMethods("/lists/{list}/tasks/{task}", ["PATCH"], async (HttpContext ctx, FakeTasks s, string list, string task) =>
        {
            var body = JsonNode.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync())?.AsObject() ?? new JsonObject();
            lock (s.Gate)
            {
                if (Find(ctx, s, list)?.Tasks.FirstOrDefault(t => t.Id == task && !t.Deleted) is not { } t) return Json(404, new JsonObject());
                if (s.RefuseTitle is { } no && t.Title == no) return Json(403, new JsonObject());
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
        api.MapDelete("/lists/{list}/tasks/{task}", (HttpContext ctx, FakeTasks s, string list, string task) =>
        {
            lock (s.Gate)
            {
                if (Find(ctx, s, list)?.Tasks.FirstOrDefault(t => t.Id == task && !t.Deleted) is not { } t) return Json(404, new JsonObject());
                t.Deleted = true; t.Updated = s.Now();
                return Results.NoContent();
            }
        });
    }

    private static List<StandList> Lists(HttpContext ctx, FakeTasks s) => s.Accounts.GetValueOrDefault((string)ctx.Items["account"]!) ?? [];
    private static StandList? Find(HttpContext ctx, FakeTasks s, string id) => Lists(ctx, s).FirstOrDefault(l => l.Id == id);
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
