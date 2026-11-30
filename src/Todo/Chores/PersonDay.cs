using System.Text.Json;
using Base.Web.Settings;

namespace Todo.Chores;

/// <summary>
/// "Today" of a person: the time of the <see cref="TimeProvider"/> (CODE-05) in the person's own time zone, the setting <c>todo.zone</c> (OPS-03).
/// A chore is due on a day, not at an instant (docs/ARCHITECTURE.md, section 2).
/// </summary>
public sealed class PersonDay(SettingsStore settings, TimeProvider clock)
{
    public const string ZoneKey = "todo.zone", DefaultZone = "Europe/Berlin";

    /// <summary>The setting: an IANA name the system knows, at most 64 characters.</summary>
    public static SettingRule Rule => new(ZoneKey, SettingScope.Person, v =>
        v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 64 } s && TimeZoneInfo.TryFindSystemTimeZoneById(s, out _) ? JsonSerializer.Serialize(s) : null);

    public async Task<TimeZoneInfo> ZoneAsync(Guid userId, CancellationToken ct)
    {
        var all = await settings.GetAllAsync(userId, ct);
        var name = all.TryGetValue(ZoneKey, out var json) ? JsonSerializer.Deserialize<string>(json) : null;
        return name is not null && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? zone
            : TimeZoneInfo.TryFindSystemTimeZoneById(DefaultZone, out var fallback) ? fallback : TimeZoneInfo.Utc;
    }

    public DateTimeOffset Now => clock.GetUtcNow();

    public static DateOnly TodayIn(TimeZoneInfo zone, DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    /// <summary>Noon of a day in the zone, as an instant: the time of a completion entered afterwards.</summary>
    public static DateTimeOffset NoonOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}
