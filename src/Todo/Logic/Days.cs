using Base.Service;

namespace Todo.Logic;

/// <summary>The day of a person: the time of the <see cref="TimeProvider"/> (CODE-05) in the zone base 1.0 keeps for the caller (<see cref="Zones"/>). todo keeps no zone setting of its own.</summary>
public static class Days
{
    public static DateOnly Today(Zones zones, Caller caller, TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zones.For(caller)).DateTime);

    /// <summary>Noon of a day in the person's zone, as an instant: the time of a completion entered afterwards.</summary>
    public static DateTimeOffset NoonOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>The instant a day begins in the person's zone (where midnight does not exist, the first hour that does).</summary>
    public static DateTimeOffset StartOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>The day of the address (<c>?day=2026-12-02</c>), or null when it is missing or not a day.</summary>
    public static DateOnly? Parse(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    public static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
