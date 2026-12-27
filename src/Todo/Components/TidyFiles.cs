using Base.Ui;

namespace Todo.Components;

/// <summary>Links the small script of the window "Aufräumen" (the line of what the key will do, the keys 1 to 4).</summary>
internal sealed class TidyFiles : IComponent
{
    public void Write(ref Html h) { h.Use("p/Tidy.js"); h.Use("p/Tidy.css"); }
}
