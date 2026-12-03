using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Todo.Google;

/// <summary>The Google sync's parts for the host: the one HttpClient, the store, the client, the tokens, the writer, the sync, the worker, and (only with the guard's switch) the stand-in.</summary>
public static class GoogleHost
{
    public static void AddGoogleSync(this WebApplicationBuilder builder)
    {
        var s = builder.Services;
        var standIn = GoogleStandInGuard.Enabled(builder.Configuration, builder.Environment);
        s.AddSingleton(new GoogleStandInGuard(standIn));
        s.TryAddSingleton(_ => GoogleHttp.Create());                       // a test registers its own first
        s.AddSingleton(standIn ? GoogleUrls.StandIn(builder.Configuration["TODO_GOOGLE_STANDIN_ORIGIN"] is { Length: > 0 } origin ? origin : "http://localhost:8080") : GoogleUrls.Real);
        s.AddSingleton<GoogleStore>();
        s.AddSingleton(sp => new GoogleClient(sp.GetRequiredService<GoogleHttp>().Client, sp.GetRequiredService<GoogleUrls>()));
        s.AddSingleton<GoogleTokens>();
        s.AddSingleton<GoogleRevoker>();
        s.AddSingleton<GoogleThrottle>();
        s.AddSingleton<GoogleWriter>();
        s.AddSingleton<GoogleSync>();
        s.AddSingleton<GoogleSyncWorker>();
        s.AddHostedService(sp => sp.GetRequiredService<GoogleSyncWorker>());
        s.AddHostedService<GoogleStandInCheck>();
        if (standIn) s.AddSingleton<StandInState>();
    }

    public static void MapGoogle(this WebApplication app)
    {
        app.MapGoogleDoors();
        if (app.Services.GetRequiredService<GoogleStandInGuard>().On) app.MapGoogleStandIn();
    }
}
