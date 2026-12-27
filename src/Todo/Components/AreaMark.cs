using System.Globalization;
using Base.Ui;

namespace Todo.Components;

/// <summary>The small mark of an area: its symbol on a tint of its colour (0 to 9, the category colours; none: the first).</summary>
internal sealed class AreaMark(string? icon, int? color, bool Large = false) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("area-mark"u8); if (Large) h.Class("large"u8);
        h.Class("cat-" + (color is >= 0 and <= 9 ? color.Value : 0).ToString(CultureInfo.InvariantCulture));
        h.Set(Attr.AriaHidden, "true");
        Icon.WriteSmall(ref h, string.IsNullOrEmpty(icon) ? "home" : icon);
        h.Close(Tag.Span);
    }
}
