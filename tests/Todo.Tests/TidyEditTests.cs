using Base.Core;
using Base.Service;
using Todo.Ai;
using Todo.Services;
using static Todo.Tests.TidyPages;

namespace Todo.Tests;

/// <summary>"Aufräumen": title, area and repeat changed in the window.</summary>
public class TidyEditTests
{
    private static Task<Result<TidyApplied>> ApplyAsync(TidyKit t, (Guid Id, string Token) who, Guid run, params TidyChoice[] items) =>
        t.Kit.RunAsync(who.Token, t.Svc<ApplyTidy>(), new TidyInput(run, 1, items));

    private static async Task<Guid> AreaAsync(TidyKit t, Guid? owner, string name)
    {
        var id = Guid.CreateVersion7();
        await t.Kit.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, $3)", id, owner, name);
        return id;
    }

    private static async Task<string> RowAsync(TidyKit t, Guid item) =>
        (string)(await t.Kit.SqlAsync("""
            select concat_ws('|', i.title, a.name, i.rule_kind, i.rule_n, i.rule_unit, i.starts_on, i.due_on, i.state) from item i left join area a on a.id = i.area_id where i.id = $1
            """, item))!;

    [Fact]
    public async Task Title_area_new_list_and_repeat_are_written_with_the_day_and_all_go_back()
    {
        await using var t = await TidyKit.StartAsync();
        var garden = await AreaAsync(t, null, "Garten");
        var a = await t.TaskAsync(null, 5, "a");
        var b = await t.TaskAsync(t.Anna.Id, 5, "b");
        var c = await t.TaskAsync(t.Anna.Id, 5, "c");
        var chore = await t.ChoreAsync(t.Anna.Id, 3, title: "water");
        var (wasA, wasB, wasC, wasChore) = (await RowAsync(t, a), await RowAsync(t, b), await RowAsync(t, c), await RowAsync(t, chore));
        var run = Guid.CreateVersion7();
        var late = t.Today.AddDays(-5).ToString("yyyy-MM-dd");

        var done = await ApplyAsync(t, t.Anna, run,
            new(a, "today", new TidyEdit("A new", AreaSet: true, Area: garden)),
            new(b, "keep", new TidyEdit(AreaSet: true, NewArea: "Spiele", Repeat: "1-week")),
            new(c, "keep", new TidyEdit(AreaSet: true, NewArea: "spiele")),
            new(chore, "done", new TidyEdit(Repeat: "once")));

        Assert.Equal((4, 0), (done.Value.Changed, done.Value.LeftAlone));
        Assert.Equal($"A new|Garten|{t.Today:yyyy-MM-dd}|open", await RowAsync(t, a));
        Assert.Equal($"b|Spiele|every|1|week|{late}|open", await RowAsync(t, b));
        Assert.Equal($"c|Spiele|{late}|open", await RowAsync(t, c));
        Assert.EndsWith("|done", await RowAsync(t, chore));
        Assert.Equal(1L, await t.Kit.SqlAsync("select count(*) from area where name = 'Spiele'"));

        Assert.Equal(4, (await t.UndoAsync(t.Anna, run)).Value.Undone);
        Assert.Equal([wasA, wasB, wasC, wasChore], [await RowAsync(t, a), await RowAsync(t, b), await RowAsync(t, c), await RowAsync(t, chore)]);
    }

    [Fact]
    public async Task A_day_of_the_persons_own_is_shown_taken_and_goes_back()
    {
        var ai = new FakeAi();
        await using var t = await TidyKit.StartAsync(more: b => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IAiClient>(b.Services, ai));
        var a = await t.TaskAsync(t.Anna.Id, 5, "a");
        await t.TaskAsync(t.Anna.Id, 4, "b");
        var was = await RowAsync(t, a);
        ai.Answers.Enqueue("""{"items":[{"n":1,"do":"noday","why":"alt","title":"Better"}]}""");
        var run = Guid.CreateVersion7();
        var window = TidyPages.Window("ai", run, 1);
        var first = await TidyPages.PostAsync(t, window, t.Anna.Token, ("do", "ask"));
        Assert.DoesNotContain("<span>von dir geändert</span>", first);
        var id = a.ToString("D");
        var on = t.Today.AddDays(9).ToString("yyyy-MM-dd");
        (string, string)[] card = [("p-ai-noday", id + ".noday"), ("t-ai-noday", id), ("c-ai-noday", "noday"), ("w-" + id, "day"), ("o-" + id, "1"),
            ("e-t0-" + id, "a"), ("e-t-" + id, "Better"), ("e-d0-" + id, ""), ("e-d-" + id, on), ("e-r0-" + id, "once"), ("repeat-" + id, "once")];

        // "Zurück zum Original" takes the suggestion off the card, "Zurück zum Vorschlag" brings it again
        var original = await TidyPages.PostAsync(t, window, t.Anna.Token, [.. card, ("reset", "orig." + id)]);
        Assert.Contains("<span>von dir geändert</span>", original);
        Assert.DoesNotContain("value=\"Better\"", original);
        var suggestion = await TidyPages.PostAsync(t, window, t.Anna.Token, [.. card, ("reset", "ai." + id)]);
        Assert.DoesNotContain("<span>von dir geändert</span>", suggestion);
        Assert.Contains("value=\"Better\"", suggestion);

        var done = await TidyPages.PostAsync(t, window, t.Anna.Token, card);
        Assert.Contains("1 geändert", done);
        Assert.Equal($"Better|{on}|open", await RowAsync(t, a));
        Assert.Equal(1, (await t.UndoAsync(t.Anna, run)).Value.Undone);
        Assert.Equal(was, await RowAsync(t, a));
    }

    [Fact]
    public async Task What_the_person_may_not_change_leaves_the_task_as_it_is()
    {
        await using var t = await TidyKit.StartAsync(o => o with { Roles = [.. o.Roles, new("helper", new Localized("Helper", "Helfer"), ["items.read", "items.write"])] });
        var helper = await t.Kit.AddPersonAsync("carl", "helper");
        var secret = await AreaAsync(t, t.Ben.Id, "Bens");
        var mine = await AreaAsync(t, t.Anna.Id, "Mine");
        var a = await t.TaskAsync(t.Anna.Id, 5, "a");
        var house = await t.TaskAsync(null, 5, "house");
        var c = await t.TaskAsync(helper.Id, 5, "c");

        var foreign = await ApplyAsync(t, t.Anna, Guid.CreateVersion7(),
            new(a, "today", new TidyEdit("changed", AreaSet: true, Area: secret)), new(house, "today", new TidyEdit(AreaSet: true, Area: mine)));
        var noRight = await ApplyAsync(t, helper, Guid.CreateVersion7(), new TidyChoice(c, "today", new TidyEdit("changed", AreaSet: true, NewArea: "New")));

        Assert.Equal((0, 2), (foreign.Value.Changed, foreign.Value.LeftAlone));
        Assert.Equal((0, 1), (noRight.Value.Changed, noRight.Value.LeftAlone));
        Assert.Equal(3L, await t.Kit.SqlAsync("select count(*) from item where version = 1"));
        Assert.Equal(2L, await t.Kit.SqlAsync("select count(*) from area"));
    }

    [Fact]
    public async Task The_cards_fields_are_kept_and_saved_by_the_windows_own_form()
    {
        var ai = new FakeAi();
        await using var t = await TidyKit.StartAsync(more: b => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IAiClient>(b.Services, ai));
        var a = await t.TaskAsync(t.Anna.Id, 5, "a");
        var id = a.ToString("D");
        ai.Answers.Enqueue("""{"items":[{"n":1,"do":"today","why":"x"}]}""");
        var run = Guid.CreateVersion7();
        var window = Window("ai", run, 1);
        await PostAsync(t, window, t.Anna.Token, ("do", "ask"));
        (string, string)[] card = [("c-ai-today", "today"), ("p-ai-today", id + ".today"), ("t-ai-today", id), ("w-" + id, "keep"), ("o-" + id, "1"),
            ("e-t0-" + id, "a"), ("e-t-" + id, "Better"), ("e-a0-" + id, ""), ("e-a-" + id, "new"), ("e-n-" + id, "Games"), ("e-r0-" + id, "once"), ("repeat-" + id, "own"), ("n-" + id, "1"), ("unit-" + id, "month"), ("month-" + id, "0"), ("from-" + id, "every")];

        await t.Kit.PostAsync("/tidy/note", t.Anna.Token, card);
        var again = await PageAsync(t, window, t.Anna.Token);
        Assert.Contains("value=\"Better\"", again);
        Assert.Contains("value=\"Games\"", again);
        // the foot's key submits the form the fields stand in
        Assert.Contains("id=\"tidy\"", again);
        Assert.Contains("form=\"tidy\"", again);

        // a mark's × takes its field back and saves nothing
        var reset = await PostAsync(t, window, t.Anna.Token, [.. card, ("reset", "t." + id)]);
        Assert.DoesNotContain("value=\"Better\"", reset);
        Assert.Equal(1, await t.ColumnAsync(a, "version"));

        await PostAsync(t, window, t.Anna.Token, card);
        Assert.Equal("Better|Games|every|1|month", await t.Kit.SqlAsync("select concat_ws('|', i.title, x.name, i.rule_kind, i.rule_n, i.rule_unit) from item i join area x on x.id = i.area_id where i.id = $1", a));
    }

    [Fact]
    public async Task The_ai_fills_the_same_fields_only_where_they_change_something_and_the_person_may()
    {
        var ai = new FakeAi();
        await using var t = await TidyKit.StartAsync(more: b => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<IAiClient>(b.Services, ai));
        var garden = await AreaAsync(t, null, "Garten");
        await AreaAsync(t, t.Ben.Id, "Bens");
        // oldest first, as the AI numbers them
        var old = await t.TaskAsync(t.Anna.Id, 40, "Blumen  giessen");
        var young = await t.TaskAsync(t.Anna.Id, 30, "blumen giessen");
        var a = await t.TaskAsync(t.Anna.Id, 20, "Rasen");
        var b = await t.TaskAsync(t.Anna.Id, 10, "Lego");
        var c = await t.TaskAsync(t.Anna.Id, 5, "Uno");
        ai.Answers.Enqueue("""
            {"items":[{"n":1,"do":"today","repeat":"1-week","title":"x"},{"n":2,"do":"done","repeat":"1-week"},
            {"n":3,"do":"today","list":"garten","title":"Rasen","repeat":"hourly"},{"n":4,"do":"today","list":"Spiele"},{"n":5,"do":"today","list":"Bens"}]}
            """);

        var items = (await t.Kit.RunAsync(t.Anna.Token, t.Svc<ProposeTidy>(), new TidyProposalInput(true, "de"))).Value.Items!;

        Assert.Contains("\"same\":1", ai.Asked[0].Text);
        Assert.Equal(
        [
            new TidyProposed(old, "done", "", Same: true),
            new TidyProposed(young, "today", "", new TidyEdit(Repeat: "1-week")),
            new TidyProposed(a, "today", "", new TidyEdit(AreaSet: true, Area: garden)),
            new TidyProposed(b, "today", ""),                 // one task is no new list
            new TidyProposed(c, "today", ""),                 // nor is another person's area
        ], items);
    }
}
