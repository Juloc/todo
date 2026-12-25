using Base.Web;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Todo.Google;

/// <summary>
/// The Google sync's parts for the host: the one HttpClient, the Tasks client, the store, the one-time move, the writer, the sync and the worker. The sign-in, the tokens and the revoke queue are the base's outside accounts
/// (<see cref="GoogleProvider"/>, <c>BaseAppOptions.Outside</c>); the base maps the connect doors and works the revoke queue.
/// </summary>
public static class GoogleHost
{
    public static void AddGoogleSync(this WebApplicationBuilder builder)
    {
        var s = builder.Services;
        s.TryAddSingleton(sp => GoogleHttp.Create(sp.GetRequiredService<GoogleApiState>()));                       // a test registers its own first
        s.TryAddSingleton(GoogleUrls.Real);                                // a test names the address of its fake of the Tasks API
        s.AddSingleton<GoogleStore>();
        s.AddSingleton<GoogleMove>();
        s.AddSingleton<GoogleAccounts>();
        s.AddSingleton(sp => new GoogleClient(sp.GetRequiredService<GoogleHttp>().Client, sp.GetRequiredService<GoogleUrls>()));
        s.AddSingleton<GoogleThrottle>();
        s.AddSingleton<GoogleWriter>();
        s.AddSingleton<GoogleSync>();
        s.AddSingleton<GoogleWake>();
        s.AddSingleton<GoogleSyncWorker>();
        s.AddHostedService(sp => sp.GetRequiredService<GoogleSyncWorker>());
    }
}
