using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Todo.Google;

namespace Todo.Tests;

/// <summary>What the sync keeps for one person (<c>google_sync</c>), as the tests read it.</summary>
internal sealed record SyncRow(Guid UserId, DateTimeOffset NextSyncAt, DateTimeOffset? LastSyncAt, DateTimeOffset? LastOkAt, int FailStreak, string? LastError);

/// <summary>
/// The app with the base's stand-in for outside accounts on (Development, BASE_OUTSIDE_STANDIN) and a fake of Google's Tasks API (<see cref="FakeTasks"/>), two people, and what the Google tests need: a service run as a person, the whole connect flow
/// through the base's doors, links, items, one sync run. Every request of the app's own clients (the base's token exchange, the account hook, the sync) goes through one handler that sends the Tasks API's path to the fake and everything else to the app.
/// </summary>
internal sealed class GoogleWorld : IAsyncDisposable
{
    private sealed class RoutingHandler : HttpMessageHandler
    {
        public HttpMessageHandler? App, Tasks;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            new HttpMessageInvoker(request.RequestUri!.AbsolutePath.StartsWith(FakeTasks.Prefix, StringComparison.Ordinal) ? Tasks! : App!).SendAsync(request, ct);
    }

    /// <summary>The name of the Lax cookie that binds a connect to its browser (the base's: <c>&lt;app&gt;_oflow_&lt;provider&gt;</c>).</summary>
    public const string FlowCookieName = "todo_oflow_google";

    public AppKit Kit { get; private set; } = null!;
    public (Guid Id, string Token) Anna { get; private set; }       // the administrator
    public (Guid Id, string Token) Ben { get; private set; }        // a member
    public IServiceProvider Services => Kit.App.Services;
    public FakeTasks Stand { get; private set; } = null!;           // Google's Tasks API
    public OutsideStandInState OAuth => Services.GetRequiredService<OutsideStandInState>();      // Google's sign-in, token and revoke (the base's)
    public GoogleStore Store => Services.GetRequiredService<GoogleStore>();
    internal GoogleSync Sync => Services.GetRequiredService<GoogleSync>();
    public HttpClient Http { get; private set; } = null!;

    public static async Task<GoogleWorld> StartAsync(bool standIn = true)
    {
        var w = new GoogleWorld { Stand = await FakeTasks.StartAsync() };
        var route = new RoutingHandler { Tasks = w.Stand.Handler };
        var urls = new GoogleUrls("http://localhost" + FakeTasks.Prefix);
        w.Kit = await AppKit.StartAsync(background: false, more: b =>
        {
            if (standIn) { b.Environment.EnvironmentName = "Development"; b.Configuration[OutsideStandInGuard.Variable] = "http://localhost"; }
            b.Services.AddSingleton(new OutsideHttp(new HttpClient(route)));
            b.Services.AddSingleton(new GoogleHttp(new HttpClient(route)));
            b.Services.AddSingleton(urls);
        }, options: _ => TodoHost.OptionsFor(urls));
        route.App = w.Kit.App.GetTestServer().CreateHandler();
        w.Http = new HttpClient(route.App) { BaseAddress = new Uri("http://localhost") };
        w.Anna = await w.Kit.AddPersonAsync("anna", "admin");
        w.Ben = await w.Kit.AddPersonAsync("ben", "member");
        await w.Kit.SqlAsync("update sessions set confirmed_at = now()");          // a sign-in counts as a confirmation of the last five minutes (the step-up of the client)
        if (standIn)
        {
            w.Stand.AccountOf = w.OAuth.AccountOf;
            await w.Svc<OutsideStore>().SetClientAsync(GoogleProvider.Name, "standin-client", OutsideStandInGuard.Secret);
        }
        return w;
    }

    public async ValueTask DisposeAsync() { Http?.Dispose(); await Kit.DisposeAsync(); await Stand.DisposeAsync(); }

    // ---- services as a person, the way a page would call them ----

    public async Task<Result<TOut>> RunAsync<TIn, TOut>(string token, Service<TIn, TOut> service, TIn input)
    {
        await using var scope = Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(token, default);
        return await rs.Run(service, input, default);
    }

    public T Svc<T>() where T : class => Services.GetRequiredService<T>();

    public async Task<Caller> CallerOfAsync(string token)
    {
        await using var scope = Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        return (await rs.ResolveCallerAsync(token, default))!;
    }

    // ---- the connect flow, by the base's doors ----

    public static string Href(string html) => WebUtility.HtmlDecode(Regex.Match(html, "href=\"([^\"]+)\"").Groups[1].Value);

    public async Task<HttpResponseMessage> PostConnectAsync(string token, string? formToken, bool origin = true)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, OutsidePaths.Connect(GoogleProvider.Name)) { Content = new FormUrlEncodedContent(formToken is null ? [] : [new("_token", formToken)]) };
        if (token.Length > 0) req.Headers.Add("Cookie", Cookies.SessionName(new AppId(TodoHost.AppIdValue), false) + "=" + token);
        if (origin) req.Headers.Add("Origin", "http://localhost");
        return await Http.SendAsync(req);
    }

    public static string? FlowCookie(HttpResponseMessage res) =>
        res.Headers.TryGetValues("Set-Cookie", out var v) ? v.Select(x => x.Split(';')[0]).FirstOrDefault(x => x.StartsWith(FlowCookieName + "=", StringComparison.Ordinal))?[(FlowCookieName.Length + 1)..] : null;

    /// <summary>The browser's way back from Google: the callback with the Lax cookie (or without).</summary>
    public Task<HttpResponseMessage> CallbackAsync(string query, string? cookie)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, OutsidePaths.Callback(GoogleProvider.Name) + "?" + query);
        if (cookie is not null) req.Headers.Add("Cookie", FlowCookieName + "=" + cookie);
        return Http.SendAsync(req);
    }

    /// <summary>Begins a connect for the person and lets the stand-in approve; returns the state and the code the callback got, and the cookie.</summary>
    public async Task<(string State, string Code, string Cookie, string AuthUrl)> BeginAsync((Guid Id, string Token) person)
    {
        var caller = await CallerOfAsync(person.Token);
        var res = await PostConnectAsync(person.Token, caller.FormToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var auth = Href(await res.Content.ReadAsStringAsync());
        var cookie = FlowCookie(res)!;
        var consent = await Http.GetAsync(auth);
        Assert.Equal(HttpStatusCode.Redirect, consent.StatusCode);
        var back = new Uri(new Uri("http://localhost"), consent.Headers.Location!.ToString());
        var q = System.Web.HttpUtility.ParseQueryString(back.Query);
        return (q["state"]!, q["code"]!, cookie, auth);
    }

    /// <summary>The whole flow: connect, consent, callback, finish under the person's own session (Todo's own finish, which wraps the base's).</summary>
    public async Task<Result<int>> ConnectAsync((Guid Id, string Token) person, string account, params string[] lists)
    {
        OAuth.Account = account;
        foreach (var l in lists) Stand.List(account, l);
        var (state, code, cookie, _) = await BeginAsync(person);
        var cb = await CallbackAsync($"code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}", cookie);
        Assert.Equal(HttpStatusCode.OK, cb.StatusCode);
        return await RunAsync(person.Token, Svc<FinishGoogle>(), new None());
    }

    // ---- links, items, runs ----

    public async Task<Guid> LinkAsync((Guid Id, string Token) person, string listTitle, Guid? area = null)
    {
        var list = (Guid)(await Kit.SqlAsync("select id from google_list where user_id = $1 and title = $2", person.Id, listTitle))!;
        var made = await RunAsync(person.Token, Svc<LinkGoogleList>(), new LinkInput(list, area));
        Assert.True(made.Ok, made.Error?.Code);
        return made.Value;
    }

    public async Task<Guid> ItemAsync(Guid? owner, Guid? area, string title, string? due = null, string state = "open")
    {
        var id = Guid.CreateVersion7();
        await Kit.SqlAsync("insert into item (id, owner_id, area_id, title, due_on, state) values ($1, $2, $3, $4, $5::date, $6)", id, owner, area, title, due, state);
        return id;
    }

    public async Task<Guid> ChoreAsync(Guid owner, Guid area, string title)
    {
        var id = Guid.CreateVersion7();
        await Kit.SqlAsync("insert into item (id, owner_id, area_id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, $2, $3, $4, 'after', 7, 'day', current_date)", id, owner, area, title);
        return id;
    }

    public Task<SyncRow?> SyncRowAsync(Guid userId) =>
        Services.GetRequiredService<NpgsqlDataSource>().FirstAsync("select user_id, next_sync_at, last_sync_at, last_ok_at, fail_streak, last_error from google_sync where user_id = $1",
            r => new SyncRow(r.GetGuid(0), r.Time(1), r.IsDBNull(2) ? null : r.Time(2), r.IsDBNull(3) ? null : r.Time(3), r.GetInt32(4), r.TextOrNull(5)), default, userId);

    public Task RunSyncAsync(Guid user) => Sync.RunAsync(user, default);

    public async Task<long> CountAsync(string sql, params object?[] args) => (long)(await Kit.SqlAsync(sql, args))!;

    public async Task<T?> ScalarAsync<T>(string sql, params object?[] args) => await Kit.SqlAsync(sql, args) is { } v and not DBNull ? (T)v : default;

    public StandList ListOf(string account, string title) => Stand.List(account, title);
}
