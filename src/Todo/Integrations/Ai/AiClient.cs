using Base.Core;
using Base.Web;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Todo.Ai;

/// <summary>
/// The one door of todo to the AI (AI-01): the base's <see cref="HubAi"/> and nothing else. It is an interface only so a test can stand in for the hub; the real one below forwards every call. The daily limit,
/// the person's switch and the hub's errors (<c>ai_off</c>, <c>ai_limit</c>, <c>ai_used_up</c>, <c>ai_unavailable</c>, <c>ai_failed</c>) are the base's.
/// </summary>
public interface IAiClient
{
    /// <summary>True when a hub is set up and the person switched the AI on.</summary>
    Task<bool> AvailableAsync(Guid user, CancellationToken ct);

    /// <summary>True when a hub is set up, whether or not the person switched the AI on.</summary>
    Task<bool> ConfiguredAsync(CancellationToken ct);

    Task<Result<string>> AskAsync(Guid user, string purpose, string system, string text, int maxTokens, CancellationToken ct);
}

internal sealed class HubAiClient(HubAi ai, HubKeyStore keys) : IAiClient
{
    public Task<bool> AvailableAsync(Guid user, CancellationToken ct) => ai.AvailableAsync(user, ct);

    public async Task<bool> ConfiguredAsync(CancellationToken ct) => (await keys.GetAiAsync(ct)).Complete;

    public Task<Result<string>> AskAsync(Guid user, string purpose, string system, string text, int maxTokens, CancellationToken ct) => ai.AskAsync(user, purpose, system, text, ct, maxTokens);
}

public static class AiHost
{
    /// <summary>Registers the door to the AI (unless a test already put its own) and the round that makes the weekly card, with its worker.</summary>
    public static void AddAi(this WebApplicationBuilder builder)
    {
        builder.Services.TryAddSingleton<IAiClient, HubAiClient>();
        builder.Services.AddSingleton<TidyProposals>();         // "Aufräumen": what the AI proposed, in memory only
        builder.Services.AddSingleton<WeekCardRound>();
        builder.Services.AddSingleton<WeekCardWorker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<WeekCardWorker>());
    }
}
