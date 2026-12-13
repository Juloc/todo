using Base.Ui;

namespace Todo.Pages;

/// <summary>
/// The settings (UI-12): the foot place of the menu, ONE page inside the app's own menu. It lists the areas, the personal ones first (the app's own, then account, look and AI of the base), then "Administration" for whoever may open it;
/// every page under the settings goes back here (<see cref="Base.Ui.Place.Parent"/> for a sub page of an area). Nothing is stored here, so the page reads nothing.
/// </summary>
[Page("/settings", "items.read")]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
    }
}
