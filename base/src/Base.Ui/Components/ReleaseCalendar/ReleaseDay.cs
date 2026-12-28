using System.Globalization;

namespace Base.Ui;

/// <summary>How a day is laid out by the time; drafts beside each other until the owner chooses.</summary>
public enum ReleaseDayForm
{
    /// <summary>One row for every three hours, on every day the same: the same time stands at the same height.</summary>
    Grid,

    /// <summary>Only the hours in which something comes out, under each other.</summary>
    Hours,

    /// <summary>Morning, afternoon and evening side by side (under each other on a phone).</summary>
    Parts,
}

/// <summary>
/// One day with everything that comes out, in the small cards of the week, sorted in roughly by the time (<see cref="Form"/>); what has no time stands first. A day is almost as high as the view it scrolls in, so that the one before and the one after show at its
/// edges: put it into an <see cref="EndlessItem"/> of an <see cref="Endless"/> with <see cref="View"/> as its class. A day with nothing is lower.
/// </summary>
public sealed class ReleaseDay(ReleaseDate date, DateOnly today) : IComponent
{
    /// <summary>The class of the <see cref="Endless"/> the days stand in.</summary>
    public const string View = "rk-days to-foot";

    private static readonly int[] Starts = [0, 6, 9, 12, 15, 18, 21];
    private static readonly (int From, string Key)[] PartsOfDay = [(0, "releases.morning"), (12, "releases.afternoon"), (18, "releases.evening")];

    public ReleaseDayForm Form { get; init; }

    /// <summary>The time now in the person's zone, for the mark in today; null: none.</summary>
    public TimeOnly? Now { get; init; }

    public void Write(ref Html h)
    {
        ReleaseParts.Use(ref h);
        var all = date.Ordered();
        var isToday = date.Day == today;
        h.Open(Tag.Div); h.Class("rk"u8); h.Class("rk-day"u8); if (isToday) h.Class("today"u8); if (all.Count == 0) h.Class("idle"u8);
        h.Open(Tag.H2); ReleaseParts.DayName(ref h, date.Day, today); h.Close(Tag.H2);
        if (all.Count == 0) ReleaseParts.None(ref h, "releases.none_day"); else Rows(ref h, all, isToday ? Now : null);
        h.Close(Tag.Div);
    }

    private void Rows(ref Html h, List<ReleaseCard> all, TimeOnly? now)
    {
        h.Open(Tag.Div); h.Class(Form == ReleaseDayForm.Parts ? "rk-parts"u8 : "rk-rows"u8); if (Form == ReleaseDayForm.Grid) h.Class("even"u8);
        var untimed = all.Where(r => r.Time is null).ToList();
        if (untimed.Count > 0) Row(ref h, h.Plain("releases.untimed"), untimed, null);
        int[] starts = Form switch
        {
            ReleaseDayForm.Grid => Starts,
            ReleaseDayForm.Parts => [.. PartsOfDay.Select(p => p.From)],
            _ => [.. all.Where(r => r.Time is not null).Select(r => r.Time!.Value.Hour).Concat(now is { } at ? [at.Hour] : []).Distinct().Order()],
        };
        for (var i = 0; i < starts.Length; i++)
        {
            var (from, to) = (starts[i], i + 1 < starts.Length ? starts[i + 1] : 24);
            bool In(TimeOnly? time) => time is { } t && t.Hour >= from && t.Hour < to;
            var name = Form == ReleaseDayForm.Parts ? h.Plain(PartsOfDay[i].Key) : from.ToString("00", CultureInfo.InvariantCulture) + ":00";
            Row(ref h, name, all.Where(r => In(r.Time)).ToList(), In(now) ? now : null);
        }
        h.Close(Tag.Div);
    }

    private static void Row(ref Html h, string name, List<ReleaseCard> cards, TimeOnly? now)
    {
        h.Open(Tag.Section); h.Class("rk-row"u8); if (now is not null) h.Class("now"u8);
        h.Open(Tag.H3); h.Text(name);
        if (now is { } at) { h.Text(" "); h.Open(Tag.Small); h.T("releases.now", "time", ReleaseParts.Clock(at)); h.Close(Tag.Small); }
        h.Close(Tag.H3);
        h.Open(Tag.Div); h.Class("rk-cards"u8);
        foreach (var card in cards) card.Write(ref h, time: true, lazy: true);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }
}
