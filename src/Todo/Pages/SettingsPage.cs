using Base.Ui;

namespace Todo.Pages;

/// <summary>
/// The settings (UI-12, UI-14): the foot place of the menu. A phone has no side menu, so it gets the list of the areas (the base's <see cref="SettingsAreas"/>); a wide screen has the same areas in the menu the settings
/// switch to, and here a short overview of the app's own ones (hidden on a phone, where the list above says the same). Nothing is stored here, so the page reads nothing.
/// </summary>
[Page("/settings", "items.read")]
public sealed class SettingsPage : Page
{
    private static readonly (string Path, string Name, string Sub, string Icon)[] Own =
    [
        ("/settings/areas", "nav.areas", "settings.sub.areas", "home"),
        ("/settings/google", "nav.google", "settings.sub.google", "cloud"),
        ("/settings/away", "nav.away", "settings.sub.away", "plane"),
        ("/settings/calendar", "nav.calendar", "settings.sub.calendar", "calendar"),
        ("/settings/reminders", "nav.reminders", "settings.sub.reminders", "bell"),
        ("/settings/ai-todo", "nav.ai", "settings.sub.tai", "star"),
    ];

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
        var rows = new IComponent[Own.Length];
        for (var i = 0; i < Own.Length; i++) rows[i] = new ListRow(new Lead(Own[i].Icon), new T(Own[i].Name), new T(Own[i].Sub)) { Href = Own[i].Path };
        page.Add(new El(Tag.Div, new Card("settings.group.todo", new RowList(rows))).Class("settings-wide"));
    }
}
