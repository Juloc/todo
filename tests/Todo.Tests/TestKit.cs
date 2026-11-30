using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Todo.Tests;

/// <summary>An own schema per test in the test database (BASE_TEST_DB; scripts/test.sh starts a throwaway PostgreSQL). Without it the database tests are skipped.</summary>
internal sealed class TestDb : IAsyncDisposable
{
    public static string? Admin => Environment.GetEnvironmentVariable("BASE_TEST_DB");
    private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
    public string ConnectionString { get; private set; } = "";
    public NpgsqlDataSource Data { get; private set; } = null!;

    public static async Task<TestDb> CreateAsync()
    {
        Assert.SkipWhen(Admin is null, "BASE_TEST_DB is not set");
        var t = new TestDb();
        await using (var admin = NpgsqlDataSource.Create(Admin!)) await admin.ExecAsync($"create schema {t._schema}", CancellationToken.None);
        t.ConnectionString = new NpgsqlConnectionStringBuilder(Admin!) { SearchPath = t._schema, MaxPoolSize = 20, ConnectionIdleLifetime = 15 }.ConnectionString;
        t.Data = NpgsqlDataSource.Create(t.ConnectionString);
        return t;
    }

    public async ValueTask DisposeAsync()
    {
        await Data.DisposeAsync();
        await using var admin = NpgsqlDataSource.Create(Admin!);
        await admin.ExecAsync($"drop schema {_schema} cascade", CancellationToken.None);
    }
}

/// <summary>The app as a real server in memory on the test schema.</summary>
internal sealed class TestApp(TestDb db) : WebApplicationFactory<Program>
{
    public const string SetupCode = "TEST-CODE-0000", Password = "correct horse battery";
    public static readonly string Key = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
    public const string Origin = "http://localhost";
    public NpgsqlDataSource Db => db.Data;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("BASE_DB", db.ConnectionString);
        builder.UseSetting("BASE_SETUP_CODE", SetupCode);
        builder.UseSetting("BASE_SECRET_KEY", Key);
    }

    public HttpClient Http() => CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false, BaseAddress = new Uri(Origin) });
}

/// <summary>A person with a session, and the calls the page makes.</summary>
internal sealed class Person(TestApp app, string name, Guid id, string cookie)
{
    public string Name { get; } = name;
    public Guid Id { get; } = id;
    public string Cookie { get; } = cookie;
    private readonly HttpClient _http = app.Http();

    public async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (method != HttpMethod.Get) { req.Headers.Add("X-Base", "1"); req.Headers.Add("Origin", TestApp.Origin); }
        req.Headers.Add("Cookie", Cookie);
        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    public Task<(HttpStatusCode Status, JsonElement Body)> Get(string url) => SendAsync(HttpMethod.Get, url);
    public Task<(HttpStatusCode Status, JsonElement Body)> Post(string url, object? body = null) => SendAsync(HttpMethod.Post, url, body ?? new { });
    public Task<(HttpStatusCode Status, JsonElement Body)> Put(string url, object body) => SendAsync(HttpMethod.Put, url, body);
    public Task<(HttpStatusCode Status, JsonElement Body)> Delete(string url) => SendAsync(HttpMethod.Delete, url);
}

internal static class TestPeople
{
    /// <summary>The first person (administrator) through the real setup, the others as rows with a session (the account flow itself is the base's to test).</summary>
    public static async Task<Person> AdminAsync(TestApp app, string name = "anna")
    {
        var http = app.Http();
        var begin = await Req(http, "/api/setup/begin", new { code = TestApp.SetupCode, user = name, password = TestApp.Password });
        var secret = JsonDocument.Parse(await begin.Content.ReadAsStringAsync()).RootElement.GetProperty("secret").GetString()!;
        var totp = Totp.Hotp(Base32.Decode(secret), DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        var finish = await Req(http, "/api/setup/finish", new { code = TestApp.SetupCode, user = name, totp });
        Assert.Equal(HttpStatusCode.OK, finish.StatusCode);
        var cookie = finish.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        var id = await app.Db.ScalarAsync<Guid>("select id from users where lower(name) = $1", CancellationToken.None, name);
        return new Person(app, name, id, cookie);
    }

    public static async Task<Person> MemberAsync(TestApp app, string cookieName, string name)
    {
        var id = Guid.NewGuid();
        await app.Db.ExecAsync("insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles) values ($1, $2, 'x', 'x', true, '{member}')", CancellationToken.None, id, name);
        var token = await app.Services.GetRequiredService<SessionStore>().CreateAsync(id, "127.0.0.1", "test");
        return new Person(app, name, id, cookieName + "=" + token);
    }

    private static Task<HttpResponseMessage> Req(HttpClient http, string url, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("X-Base", "1"); req.Headers.Add("Origin", TestApp.Origin);
        return http.SendAsync(req);
    }
}
