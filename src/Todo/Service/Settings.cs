using Base.Core;
using Base.Service;
using Todo.Ai;
using Todo.Google;

namespace Todo.Services;

/// <summary>The person's own settings of this app in one answer: reminders, the AI switches, planning in the calendar and the state of the Google sync (no token, no secret).</summary>
public sealed record SettingsView(ReminderChoice Reminders, AiChoice Ai, PlanSwitch Calendar, GoogleCard Google);

/// <summary>
/// The person's own settings of this app, composed of the four reads the settings page shows (<see cref="ReadReminderChoice"/>, <see cref="ReadAiChoice"/>, <see cref="ReadPlanSwitch"/>, <see cref="ReadGoogleCard"/>):
/// each read is the one statement of its own service, so this adds no rule and no second statement of the same data. Every row is the caller's own.
/// </summary>
[Tool]
public sealed class ReadSettings(ReadAiChoice ai) : Service<None, SettingsView>
{
    public override ServiceInfo Info => new(Op.Read, "items.read") { ForeignText = true };

    protected override async ValueTask<Result<SettingsView>> Run(Call<None> c)
    {
        var reminders = await ReadReminderChoice.ReadAsync(c);
        if (!reminders.Ok) return reminders.Error!;
        var choice = await ai.ReadAsync(c);
        if (!choice.Ok) return choice.Error!;
        var plan = await ReadPlanSwitch.ReadAsync(c);
        if (!plan.Ok) return plan.Error!;
        var google = await ReadGoogleCard.ReadAsync(c);
        if (!google.Ok) return google.Error!;
        return new SettingsView(reminders.Value, choice.Value, plan.Value, google.Value);
    }
}
