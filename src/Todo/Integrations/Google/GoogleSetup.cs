using Base.Core;
using Base.Service;
using Base.Web;

namespace Todo.Google;

/// <summary>
/// The two steps To-Do declares on the base's guided setup (<c>BaseAppOptions.Setup</c>, base decisions 796 and 797): the administrator's "Set up Google Tasks" (the guide page and the client file) and each person's "Connect Google Tasks".
/// To-Do builds no wizard of its own; the checks only read (<see cref="ReadGoogleClient"/>, <see cref="ReadGoogleCard"/>).
/// </summary>
public static class GoogleSetup
{
    public const string AppKey = "google";
    public const string PersonKey = "google-connect";
    public const string GuidePath = GoogleProvider.ReturnPath + "/setup";

    public static IReadOnlyList<SetupStep> Steps { get; } =
    [
        new(AppKey, new Localized("Set up Google Tasks", "Google Tasks einrichten"),
            new Localized("Only if you want Google Tasks: about ten minutes in the Google console, then drop one file here.",
                "Nur wenn du Google Tasks willst: etwa zehn Minuten in der Google-Konsole, dann legst du hier eine Datei ab."),
            GuidePath, true, async call =>
            {
                var r = await call.Run(call.Service<ReadGoogleClient>(), new None());
                return r.Ok && r.Value.Present;
            }) { HasForm = true },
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
                var r = await call.Run(call.Service<ReadGoogleCard>(), new None());
                return r.Ok && r.Value.Configured;
            },
        },
    ];
}
