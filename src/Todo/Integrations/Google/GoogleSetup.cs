using Base.Ui;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Todo.Google;

/// <summary>
/// The two steps To-Do declares on the base's guided setup (<c>BaseAppOptions.Setup</c>, base decisions 796 and 797): the administrator's "Set up Google" (the base's ready step <see cref="OutsideSetup.ClientStep"/>: guide page, client file and check are the base's) and each person's "Connect Google Tasks".
/// To-Do builds no wizard of its own; the person step's checks only read (<see cref="ReadGoogleCard"/>).
/// </summary>
public static class GoogleSetup
{
    /// <summary>The old address of To-Do's own guide: it only redirects to the base's guide now.</summary>
    public const string GuidePath = GoogleProvider.ReturnPath + "/setup";
    public const string PersonKey = "google-connect";

    /// <summary>What stands before a connect: the client is this installation's own or the one of JulOS, the base knows.</summary>
    private static async ValueTask<OutsideWayKind?> WayAsync(SetupCall call) =>
        await call.Run(call.Service<ReadOutsideWay>(), new OutsideProviderInput(GoogleProvider.Name)) is { Ok: true } way ? way.Value.Kind : null;

    public static IReadOnlyList<SetupStep> Steps { get; } =
    [
        // only without a link to JulOS: with one the client is the one of JulOS, and the person's step leads to the page that says what is missing
        OutsideSetup.ClientStep(GoogleProvider.Name) with { Applies = async call => await WayAsync(call) is null or OutsideWayKind.NoHub },       // the base's guide, file drop and check (OutsidePaths.Guide); the key is outside-google
        new(PersonKey, new Localized("Connect Google Tasks", "Google Tasks verbinden"),
            new Localized("Connect your Google account and link the lists that stay in step with your areas.",
                "Verbinde dein Google-Konto und verknüpfe die Listen, die mit deinen Bereichen im Gleichschritt bleiben."),
            GoogleProvider.ReturnPath, true, async call =>
            {
                var r = await call.Run(call.Service<ReadGoogleCard>(), new None());
                return r.Ok && r.Value.Status == "connected" && r.Value.LastSyncAt is not null && Array.Exists(r.Value.Lists, l => l.Chosen);
            })
        {
            Scope = SetupScope.Person,
            Permission = "items.write",
            Applies = async call =>
            {
                return await WayAsync(call) is not (null or OutsideWayKind.NoHub);
            },
        },
    ];
}
