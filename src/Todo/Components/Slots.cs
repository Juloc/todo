using Base.Ui;
using Todo.Data;

namespace Todo.Components;

/// <summary>The slot calendar planned an item into, as words.</summary>
internal static class Slots
{
    /// <summary>When the slot starts: the time alone today, else the day as a list writes it and the time (in the reader's zone). <paramref name="beside"/> is the day that stands next to it: it is not said twice.</summary>
    internal static string PlannedAt(FormatSpec format, TimeZoneInfo zone, SlotSpan slot, DateOnly today, DateOnly? beside = null)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.Start, zone).DateTime);
        Span<char> b = stackalloc char[Format.BufferSize];
        var at = new string(b[..Format.Clock(b, slot.Start, zone)]);
        return day == (beside ?? today) ? at : new string(b[..Format.Column(b, day, format)]) + " " + at;
    }
}
