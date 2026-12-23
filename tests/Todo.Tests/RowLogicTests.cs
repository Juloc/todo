using Todo.Components;
using Todo.Data;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>The pure rules of slice B (docs/PLAN-daily-use.md): the meta line of a row and the day buttons of the form.</summary>
public class RowLogicTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

    private static ItemRow Item(bool household = true, string? area = null, Rule? rule = null, TimeOnly? time = null, string? holds = null, int total = 0, int done = 0, bool rotates = false, string? assignee = null) =>
        new(Guid.NewGuid(), "x", household, area, null, rule, null, null, null, "open", false, 1, null, null, null, assignee, rotates, holds, null, time, total, done);

    private static MetaKind[] Kinds(List<MetaPart> parts) => [.. parts.Select(p => p.Kind)];

    [Fact]
    public void A_late_chore_says_how_late_then_how_it_comes_back_the_area_and_nothing_about_the_household()
    {
        var parts = RowMeta.Parts(Item(area: "Bad", rule: new Rule("after", 7, "day", 0)), 3, null);
        Assert.Equal([MetaKind.Late, MetaKind.Rule, MetaKind.Area], Kinds(parts));
        Assert.Equal(3, parts[0].N);
    }

    [Fact]
    public void A_private_item_says_Privat_and_a_given_one_says_for_whom()
    {
        Assert.Equal([MetaKind.Private], Kinds(RowMeta.Parts(Item(household: false), 0, null)));
        Assert.Equal([MetaKind.For], Kinds(RowMeta.Parts(Item(household: false), 0, "sam")));
        Assert.Empty(RowMeta.Parts(Item(), 0, null));
    }

    [Fact]
    public void The_time_comes_before_the_rule_and_a_rotation_says_reihum_instead_of_the_rule()
    {
        var parts = RowMeta.Parts(Item(rule: new Rule("every", 1, "week", 0), time: new TimeOnly(18, 0), rotates: true), 0, "sam");
        Assert.Equal([MetaKind.Time, MetaKind.Rotates, MetaKind.For], Kinds(parts));
    }

    [Fact]
    public void A_high_importance_is_said_in_words_after_the_day_and_the_others_say_nothing()
    {
        Assert.Equal([MetaKind.Late, MetaKind.First], Kinds(RowMeta.Parts(Item() with { Priority = 1 }, 2, null)));
        Assert.Equal([MetaKind.Day, MetaKind.First], Kinds(RowMeta.Parts(Item() with { Priority = 1 }, 0, null, D("2026-12-14"))));
        Assert.Empty(RowMeta.Parts(Item() with { Priority = 3 }, 0, null));
    }

    [Fact]
    public void A_checklist_shows_its_progress_and_a_day_only_where_the_list_mixes_days()
    {
        var parts = RowMeta.Parts(Item(holds: "checklist", total: 3, done: 1), 0, null, D("2026-12-14"));
        Assert.Equal([MetaKind.Day, MetaKind.Checklist], Kinds(parts));
        Assert.Equal(1, parts[1].N);
        Assert.Equal(3, parts[1].Of);
        Assert.Equal([MetaKind.Late], Kinds(RowMeta.Parts(Item(), 2, null, D("2026-12-09"))));      // a late row names no extra day
    }

    [Fact]
    public void Labels_close_the_meta_line_after_the_area_and_the_person_at_most_three()
    {
        ItemLabel L(string n, int c) => new(Guid.Empty, Guid.Empty, n, c, true);
        var parts = RowMeta.Parts(Item(area: "Bad"), 0, "sam", null, [L("a", 1), L("b", 2), L("c", 3), L("d", 4)]);
        Assert.Equal([MetaKind.Area, MetaKind.For, MetaKind.Label, MetaKind.Label, MetaKind.Label], Kinds(parts));
        Assert.Equal(["a", "b", "c"], parts.Where(p => p.Kind == MetaKind.Label).Select(p => p.Text).ToArray());
        Assert.Equal(2, parts[3].N);
    }

    [Theory]
    [InlineData("today", "2026-12-11")]          // a Friday
    [InlineData("tomorrow", "2026-12-12")]
    [InlineData("weekend", "2026-12-12")]        // the coming Saturday
    [InlineData("nextweek", "2026-12-14")]       // the Monday after
    public void The_day_buttons_mean_what_they_say_from_a_Friday(string choice, string expected) => Assert.Equal(D(expected), DayChoice.Resolve(choice, D("2026-12-11")));

    [Fact]
    public void The_weekend_is_today_on_a_Saturday_and_next_week_is_always_a_later_Monday()
    {
        Assert.Equal(D("2026-12-12"), DayChoice.Resolve("weekend", D("2026-12-12")));
        Assert.Equal(D("2026-12-13"), DayChoice.Resolve("weekend", D("2026-12-13")));
        Assert.Equal(D("2026-12-21"), DayChoice.Resolve("nextweek", D("2026-12-14")));      // on a Monday: the Monday after
        Assert.Null(DayChoice.Resolve("date", D("2026-12-11")));
        Assert.Null(DayChoice.Resolve(null, D("2026-12-11")));
    }

    [Fact]
    public void An_existing_day_selects_its_button()
    {
        var today = D("2026-12-11");
        Assert.Equal("today", DayChoice.Of(today, today));
        Assert.Equal("tomorrow", DayChoice.Of(D("2026-12-12"), today));
        Assert.Equal("date", DayChoice.Of(D("2026-12-20"), today));
        Assert.Equal("", DayChoice.Of(null, today));
    }
}
