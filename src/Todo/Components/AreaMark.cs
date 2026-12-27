using Base.Ui;

namespace Todo.Components;

/// <summary>The sign of an area: its icon on a small tile, tinted by its colour (0 to 9, the base's category colours) when it has one. The same everywhere an area is named.</summary>
internal sealed class AreaMark(string? icon, int? color, bool Large = false) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("area-mark"u8); if (Large) h.Class("large"u8); if (color is { } c and >= 0 and <= 9) h.Class("cat-" + c);
        Icon.WriteSmall(ref h, string.IsNullOrEmpty(icon) ? "home" : icon);
        h.Close(Tag.Span);
    }
}
