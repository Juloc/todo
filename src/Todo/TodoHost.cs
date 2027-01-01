using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Npgsql;
using Todo.Ai;
using Todo.Google;
using Todo.Reminders;
using Todo.Services;

namespace Todo;

/// <summary>
/// todo on base 1.0 (docs/ARCHITECTURE.md): its definition (id, name, colour, menu, roles with their permissions, migrations) and the four calls of the base. Seeing an item is decided by
/// the visibility condition (Logic/Visible), not by a role: both roles see exactly the household's items and their own (section 5).
/// </summary>
public static class TodoHost
{
    public const string AppIdValue = "todo";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(TodoHost).Assembly, "todo");

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options => OptionsFor(GoogleUrls.Real);

    /// <summary>The same definition with the Google Tasks addresses a test names (the account hook asks Tasks, so it needs the address of its fake).</summary>
    public static BaseAppOptions OptionsFor(GoogleUrls google) => new(AppIdValue, "To-Do", typeof(TodoHost).Assembly)
    {
        Migrations = [Migrations],
        Embeddable = true,                // JulOS shows Todo as a window of its desktop and its widget in a tile (SHELL-04): frame-ancestors only the linked hub
        Description = new Localized("Chores and tasks of the household: what is due today, ticked off in one tap, and when and how often each was done.",
            "Aufgaben und Hausarbeit des Haushalts: was heute dran ist, in einem Tipp abgehakt, und wann und wie oft es erledigt wurde."),
        Icon = "check",                   // the symbol where no picture fits
        AppIcon = "to-do",                // the designed icon of the family (base decisions 778, 843): menu, browser tab, installed app and the hub
        AccentColor = "#3bca8c",          // the same as --accent-color in Assets/app.css (COLOR-01)
        AccentHue = 156,                  // its hue, for /api/about and the hub's tile
        // the menu (UI-10, UI-12 to UI-16): Eingang, Today, Upcoming and all items (base cannot leave one place out of the phone's pill: the pill swipes); the settings are the foot place, and the app's own areas (areas, Google Tasks, away, calendar, reminders, AI) are settings areas
        // in the group "Personal" (the people of the household in "Administration", UI-12): the one settings page lists them; the base adds its own after them
        // ONE entry "KI": todo's switches are the first tab of the base's AI area (decision 439)
        AiTab = new AiAppTab("/settings/ai-todo", "aiset.tab", Ic.CheckCircle),
        Places =
        [
            new("/", "nav.list", "check-circle", "items.read", Also: ["/items", "/inbox", "/upcoming", "/done"]),
            new("/areas", "nav.areas", "list", "items.read", Also: ["/settings/areas"]),
            // only where there is more than one person (Build gives the check)
            new("/persons", "nav.persons", "users", "items.read"),
            new Place("/settings", "settings.title", "sliders", "items.read", Foot: true) { NotInSettingsMenu = true },
            new("/settings/labels", "nav.labels", "bookmark", "items.read", SettingsGroup: "settings.group.person", SubKey: "settings.sub.labels"),
            new("/settings/google", "nav.google", "cloud", "items.read", SettingsGroup: "settings.group.person", SubKey: "settings.sub.google"),
            new("/settings/calendar", "nav.calendar", "calendar", "items.read", Also: ["/settings/calendar/import"], SettingsGroup: "settings.group.person", SubKey: "settings.sub.calendar"),
            new("/settings/reminders", "nav.reminders", "bell", "items.read", SettingsGroup: "settings.group.person", SubKey: "settings.sub.reminders"),
            new("/settings/away", "nav.away", "plane", "items.read", SettingsGroup: "settings.group.person", SubKey: "settings.sub.away"),
            new("/people", "people.title", "user", BasePermissions.People, Also: ["/invite"], SettingsGroup: "settings.group.system", SubKey: "todo.settings.sub.people"),
        ],
        // the hub's AI app may call the tools (Service/*.cs, Texts/tools.en.txt) as one person, once an administrator has connected it (Settings, Connections); the scope is the only wiring
        // and calendar (another app of the family) may be connected with the scope "plan": it reads a person's open items and reports progress through the door /api/v1 (docs/ARCHITECTURE.md, section 9)
        Connect = new ConnectOptions { Scopes = [ConnectScope.Tools, PlanDoor.ConnectScope] },
        Doors = [PlanDoor.Door],
        // reminders go through the base's outbox to the hub (CONTRACT-04, docs/ARCHITECTURE.md section 10); the hub keeps quiet hours, limits and each person's choice
        SendsHubMessages = true,
        // the widget "Due today" for the desk and a phone's home (SHELL-04): a part of the app at /widgets/today (Pages/TodayWidget.cs)
        Widgets = [new("today", new Localized("Due today", "Heute fällig"), [WidgetSize.Small, WidgetSize.Wide, WidgetSize.Large], Pages.TodayWidget.Address, "items.read")],
        // Google Tasks: the base connects a person's Google account (the doors /outside/google/connect and /callback, the sealed tokens, the revoke queue); the sync keeps only its own columns (docs/GOOGLE-SYNC.md)
        Outside = new OutsideOptions([GoogleProvider.Of(google)]),
        // the guided setup (base decisions 796, 797): the administrator sets Google up with the guide page, each person connects (Integrations/Google/GoogleSetup.cs)
        Setup = GoogleSetup.Steps,
        // the way "Aufräumen" was last used (Pages/TidyPage.cs)
        // and where To-Do was last, to open there again (Components/LastView.cs)
        Settings = [SettingRule.OneOf(Pages.TidyPage.WayKey, SettingScope.Person, Pages.TidyPage.Ways), SettingRule.OneOf(Pages.TaskPosts.WayKey, SettingScope.Person, Pages.TaskPosts.Ways),
            SettingRule.Text(Components.LastView.Computer, SettingScope.Person, 60), SettingRule.Text(Components.LastView.Phone, SettingScope.Person, 60),
            SettingRule.Text(Components.LastView.PersonComputer, SettingScope.Person, 40), SettingRule.Text(Components.LastView.PersonPhone, SettingScope.Person, 40)],
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied"), ["items.read", "items.write", "areas.write"]),
        ],
    };

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition (a place of the menu that only some roles may open).
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        var family = new Components.FamilySize();
        builder.AddBase(family.Menu(options is null ? Options : options(Options)));
        builder.Services.AddSingleton(family);
        builder.Services.AddHttpContextAccessor();      // the door of calendar asks which connected app's key passed (CreateFromCalendar: the item is delivered per app and ref)
        builder.Services.AddSingleton<Components.TodoBadges>();
        builder.Services.AddScoped<Components.LastView>();
        builder.Services.AddSingleton<Base.Ui.IMenuBadges>(sp => sp.GetRequiredService<Components.TodoBadges>());      // the menu's counts on every page (the four lists), from memory
        builder.Services.AddScoped<Base.Ui.IHintNames, Services.ItemHintNames>();      // the toast names its item when this person may read it (decision 571)
        builder.Services.AddBinPurge("item");      // the bin for items (decision 484): what was deleted more than 30 days ago goes for good, once an hour
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.ValueCountLimit = 8192);      // "Aufräumen": up to 500 cards of a dozen fields
        builder.AddReminders();         // docs/ARCHITECTURE.md, section 10: the round that queues reminders for the hub, and its worker
        builder.AddAi();                // docs/ARCHITECTURE.md, section 13: the door to the base's HubAi, the weekly card's round and its worker
        builder.AddGoogleSync();        // docs/GOOGLE-SYNC.md: the Tasks client, the sync and its worker (the connect doors are the base's: BaseAppOptions.Outside)
        var app = builder.Build();
        var badges = app.Services.GetRequiredService<Components.TodoBadges>();
        app.Use(async (context, next) => { await next(); if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)) badges.Touch(); });      // a write makes the menu's counts older than it (TodoBadges.Ensure)
        app.UseBase();
        app.MapBase();
        app.MapLiveStream(Google.GoogleLive.Stream, "items.read", caller => Google.GoogleLive.Topic(caller.UserId));          // the Google page: a sync is through
        app.MapLiveStream(Services.Tidy.Stream, "items.read", caller => Services.Tidy.Topic(caller.UserId));      // the list row of "Aufräumen": how far Google is
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.Services.GetRequiredService<GoogleMove>().RunAsync();      // the stopgap's connections and client move into the base's outside accounts (once; docs/GOOGLE-SYNC.md)
        // the menu knows from the first page whether there is more than one person
        await using (var count = app.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand($"select count(*)::int from users u where {Services.Family.Person}"))
            app.Services.GetRequiredService<Components.FamilySize>().See((int)(await count.ExecuteScalarAsync())!);
        await app.StartAsync();
    }
}

public static class TodoProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await TodoTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(TodoTools.CodeNow(key)); return; }

        var app = TodoHost.Build(args);
        await TodoHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class TodoTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = TodoHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}
