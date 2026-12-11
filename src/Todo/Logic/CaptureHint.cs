namespace Todo.Logic;

/// <summary>What the line after a capture says about the new item: its title, when it is due and its area, the parts that exist joined by " · ". Pure, so it is tested without a page.</summary>
public static class CaptureHint
{
    /// <summary>"Take out the bins · Sat 12 Dec, 18:00 · Kitchen": <paramref name="day"/> is the day already written in the person's language (null: no day), the time follows it as <c>HH:mm</c>; a time without a day stands alone.</summary>
    public static string What(string title, string? day, TimeOnly? time, string? area)
    {
        var parts = new List<string>(3) { title };
        var when = (day, time) switch
        {
            (null or "", { } t) => Clock(t),
            ({ } d, { } t) => d + ", " + Clock(t),
            ({ } d, null) when d.Length > 0 => d,
            _ => null,
        };
        if (when is not null) parts.Add(when);
        if (!string.IsNullOrWhiteSpace(area)) parts.Add(area);
        return string.Join(" · ", parts);
    }

    private static string Clock(TimeOnly t) => t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
