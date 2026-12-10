using Base.Core;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Logic;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// Settings, Reminders (docs/ARCHITECTURE.md, section 10): the person's own choice, on or off and at what time of day the reminder "due today" comes (07:30 until they choose another), and the plain fact that reminders reach only a person who signs in
/// through the hub. Quiet hours and limits are the hub's. One service call. An item can also say "no reminder" in its own form.
/// </summary>
[Page("/settings/reminders", "items.read", MaxBody = 4096)]
public sealed class ReminderPage(ReadReminderChoice read, SaveReminderChoice save) : Page
{
    private ReminderChoice _choice = new(true, Logic.ReminderRules.DefaultMinute, false);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choice = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new ReminderInput(form.Get("enabled") == "1", form.Get("at") ?? ""));
        return result.Ok ? PageResult.Redirect("/settings/reminders", "hint.reminders_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("reminders.title").Sub("reminders.sub").Layout("narrow stack");
        if (!_choice.Hub) page.Add(new Notice("warn", new T("reminders.no_hub")));
        page.Add(new Card("reminders.card", new Form("/settings/reminders",
            Tip.Beside(new FormSwitch("enabled", "reminders.enabled", Form, _choice.Enabled), "enabled-tip", "reminders.enabled_hint"),
            Tip.Beside(new FormControl("at", "reminders.at", Form, ControlKind.Time, start: _choice.AtText).Required(), "at-tip", "reminders.at_hint")) { Id = "reminders-form" }));
        // one save per area, in the pill (UI-26)
        page.Add(new ActionBar(null, null, new Button("common.save", ButtonKind.Primary) { FormId = "reminders-form", IconName = Ic.Check }) { Pill = true });
    }
}
