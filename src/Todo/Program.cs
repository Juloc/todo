using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Settings;
using Todo.Areas;
using Todo.Chores;

// The health check of the container: dotnet Todo.dll health
if (await BaseApp.RunCommandAsync(args) is { } exitCode) return exitCode;

var builder = WebApplication.CreateSlimBuilder(args);
// The one place where the app says what it is (read by /api/about, the sign-in pages and the people management).
builder.AddBase(new BaseAppOptions("todo", "Todo", typeof(Program).Assembly)
{
    Description = new Localized("Chores and tasks of the household: what is due today, and when and how often it was done.", "Aufgaben und Hausarbeit: was heute dran ist, und wann und wie oft es erledigt wurde."),
    Icon = "check",
    AccentHue = 299,                                  // the same number as --accent-hue in wwwroot/app.css
    Start = "/",
    Roles =
    [
        new AppRole("admin", new Localized("Administrator", "Administration")),
        new AppRole("member", new Localized("Member", "Mitglied")),
    ],
    Migrations = [MigrationSet.FromAssembly(typeof(Program).Assembly, "app")],
    Settings = [PersonDay.Rule],
    ShellPaths = ["/chores.js"],                     // the pages of the chores, kept by the service worker with the shell (SEC-08)
});
builder.Services.AddSingleton<AreaStore>();
builder.Services.AddSingleton<ChoreStore>();
builder.Services.AddSingleton<PersonDay>();

var app = builder.Build();
await app.StartBaseAsync();
app.UseBase();
app.MapBase();
app.MapAreas();
app.MapChores();
app.Run();
return 0;

public partial class Program;
