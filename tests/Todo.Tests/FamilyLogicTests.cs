using Base.Core;
using Todo.Data;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>Who is next in a rotating chore, who a row is for, and who did it how often (docs/ARCHITECTURE.md, section 3): pure logic, so every case is a few lines (TEST-01).</summary>
public class FamilyLogicTests
{
    private static readonly Guid Sam = Guid.Parse("00000000-0000-7000-8000-0000000000a1"), Alex = Guid.Parse("00000000-0000-7000-8000-0000000000a2"), Robin = Guid.Parse("00000000-0000-7000-8000-0000000000a3");
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Day = D("2026-12-07");

    private static Seat[] Seats(int sam, int alex, int robin) => [new(Sam, "sam", 0, sam), new(Alex, "alex", 1, alex), new(Robin, "robin", 2, robin)];

    [Fact]
    public void Whoever_did_it_the_fewest_times_is_next()
    {
        Assert.Equal(Alex, Rotation.Next(Seats(5, 2, 4), [], Day)!.User);
        Assert.Equal(Robin, Rotation.Next(Seats(5, 2, 1), [], Day)!.User);
    }

    [Fact]
    public void The_forecast_advances_one_step_per_occurrence_and_skips_who_is_away_on_that_day()
    {
        var days = new[] { D("2026-12-07"), D("2026-12-08"), D("2026-12-09"), D("2026-12-10") };
        var away = new[] { new AwaySpan(Alex, D("2026-12-08"), D("2026-12-08")) };
        var turns = Rotation.Sequence(Seats(0, 0, 0), away, days);
        Assert.Equal([Sam, Robin, Alex, Sam], turns.Select(t => t!.User));          // the second occurrence skips Alex, who is then first in line on the third
        Assert.Equal(Rotation.Next(Seats(0, 0, 0), away, days[0])!.User, turns[0]!.User);       // the first is who is next now
        Assert.DoesNotContain(Rotation.Sequence([], [], days), t => t is not null);
    }

    [Fact]
    public void A_tie_goes_to_the_first_in_the_fixed_order_whatever_the_order_the_list_comes_in()
    {
        Assert.Equal(Sam, Rotation.Next(Seats(3, 3, 3), [], Day)!.User);
        Assert.Equal(Alex, Rotation.Next(Seats(4, 3, 3), [], Day)!.User);
        Assert.Equal(Alex, Rotation.Next([new(Robin, "robin", 2, 3), new(Alex, "alex", 1, 3), new(Sam, "sam", 0, 4)], [], Day)!.User);
    }

    [Fact]
    public void A_person_who_is_away_on_the_due_day_is_skipped_and_both_ends_of_the_span_count()
    {
        var away = new[] { new AwaySpan(Alex, D("2026-12-05"), D("2026-12-07")) };
        Assert.Equal(Robin, Rotation.Next(Seats(5, 2, 4), away, D("2026-12-05"))!.User);     // first day of the span
        Assert.Equal(Robin, Rotation.Next(Seats(5, 2, 4), away, D("2026-12-07"))!.User);     // last day of the span
        Assert.Equal(Alex, Rotation.Next(Seats(5, 2, 4), away, D("2026-12-08"))!.User);      // back
        Assert.Equal(Alex, Rotation.Next(Seats(5, 2, 4), away, D("2026-12-04"))!.User);      // not yet away
    }

    [Fact]
    public void Away_is_judged_on_the_due_day_of_that_person_only()
    {
        var away = new[] { new AwaySpan(Sam, D("2026-12-07"), D("2026-12-07")), new AwaySpan(Alex, D("2026-12-01"), D("2026-12-02")) };
        Assert.Equal(Alex, Rotation.Next(Seats(0, 1, 1), away, Day)!.User);                  // Sam is away, Alex's span is over
    }

    [Fact]
    public void When_everybody_is_away_the_first_in_order_is_next_and_nobody_is_next_for_an_empty_rotation()
    {
        var away = new[] { new AwaySpan(Sam, Day, Day), new AwaySpan(Alex, Day, Day), new AwaySpan(Robin, Day, Day) };
        Assert.Equal(Sam, Rotation.Next(Seats(9, 1, 0), away, Day)!.User);
        Assert.Null(Rotation.Next([], [], Day));
    }

    private static ItemRow Chore(Guid id, Guid? assignee = null, bool rotates = false) =>
        new(id, "Take out the bins", true, null, null, new Rule("every", 1, "day", 0), D("2026-12-07"), null, null, "open", false, 1, null, null, assignee, assignee is null ? null : "alex", rotates);

    [Fact]
    public void An_item_given_to_another_person_stands_under_others_and_counts_neither_in_the_strip_nor_in_open()
    {
        var mine = Chore(Guid.NewGuid(), Sam);
        var alexs = Chore(Guid.NewGuid(), Alex);
        var everyones = Chore(Guid.NewGuid());
        var view = TodayPlan.Plan([mine, alexs, everyones], [], Day, Day, false, Sam);
        Assert.Equal(2, view.Open);
        Assert.Equal(2, view.Rows.Length);
        Assert.Single(view.Others);
        Assert.Equal(alexs.Id, view.Others[0].Item.Id);
        Assert.Equal(1, view.OthersOpen);
        Assert.Equal(2, view.Strip[0].Due);                                                   // Monday: mine and everyone's
    }

    [Fact]
    public void A_rotating_chore_stands_on_the_day_of_the_person_whose_turn_it_is_and_the_turn_follows_the_away_days()
    {
        var bins = Chore(Guid.NewGuid(), rotates: true);
        var book = new RotationBook(new Dictionary<Guid, List<Seat>> { [bins.Id] = [.. Seats(2, 1, 1)] }, [new AwaySpan(Alex, D("2026-12-08"), D("2026-12-09"))]);
        // Monday: Alex (fewest, first of the two in order); Tuesday: Alex is away, so Robin
        var alexView = TodayPlan.Plan([bins], [], Day, Day, false, Alex, book);
        Assert.Single(alexView.Rows);
        Assert.Equal("alex", alexView.Rows[0].ForName);
        Assert.Equal([1, 0, 0, 1, 0, 0, 1], alexView.Strip.Select(d => d.Due));                // the turn goes round day by day (Alex, Robin, Sam, Alex, Robin, Sam, Alex), Alex is away on Tuesday and Wednesday
        var samView = TodayPlan.Plan([bins], [], Day, Day, false, Sam, book);
        Assert.Empty(samView.Rows);
        Assert.Equal("alex", samView.Others[0].ForName);
        var tuesday = TodayPlan.Plan([bins], [], Day, D("2026-12-08"), false, Sam, book);
        Assert.Equal("robin", tuesday.Others[0].ForName);
    }

    [Fact]
    public void Who_did_it_how_often_counts_the_last_30_days_and_the_year_per_person_and_a_gone_account_on_its_own()
    {
        var today = Day;
        (DateOnly, Guid?, string?)[] done =
        [
            (today, Sam, "sam"), (today.AddDays(-10), Sam, "sam"), (today.AddDays(-40), Sam, "sam"), (today.AddDays(-100), Alex, "alex"), (today.AddDays(-2), Alex, "alex"),
            (today.AddDays(-5), null, null), (today.AddDays(-400), Robin, "robin"),
        ];
        var counts = ItemStats.PerPerson(done, today);
        Assert.Equal([(Sam, 2, 3), (Alex, 1, 2)], counts.Where(c => c.UserId is not null).Select(c => (c.UserId, c.Last30, c.Year)));
        Assert.Contains(counts, c => c.UserId is null && c.Last30 == 1 && c.Year == 1);
        Assert.DoesNotContain(counts, c => c.UserId == Robin);                                // more than a year back
    }

    [Fact]
    public void An_assignment_is_one_person_or_a_rotation_of_two_or_more_of_a_chore_and_never_both()
    {
        Assert.Null(Who.Check(null, [], true));
        Assert.Null(Who.Check(Sam, [], false));                                               // given to a person: a task is fine
        Assert.Null(Who.Check(null, [Sam, Alex], true));
        Assert.Equal(Validator.NotValid, Who.Check(Sam, [Sam, Alex], true)!.Fields!["rota"]);
        Assert.Equal(Validator.TooShort, Who.Check(null, [Sam], true)!.Fields!["rota"]);
        Assert.Equal(Validator.NotValid, Who.Check(null, [Sam, Alex], false)!.Fields!["rota"]);
        Assert.Equal(Validator.NotValid, Who.Check(null, [Sam, Sam], true)!.Fields!["rota"]);
    }

    [Fact]
    public void A_private_item_may_be_given_only_to_its_owner_and_the_people_it_is_shared_with()
    {
        Assert.True(Who.MayHave(Sam, [Alex], Sam));
        Assert.True(Who.MayHave(Sam, [Alex], Alex));
        Assert.False(Who.MayHave(Sam, [Alex], Robin));
        Assert.True(Who.MayHave(null, [], Robin));                                            // a household item: anybody
    }

    [Fact]
    public void Within_a_day_the_timed_rows_come_first_by_time_and_the_rest_by_title()
    {
        ItemRow At(string title, string? time) => Chore(Guid.NewGuid()) with { Title = title, Time = time is null ? null : TimeOnly.Parse(time, System.Globalization.CultureInfo.InvariantCulture) };
        var view = TodayPlan.Plan([At("Alpha", null), At("Zulu", "07:30"), At("Mike", "18:00"), At("Bravo", null)], [], Day, Day, false);
        Assert.Equal(["Zulu", "Mike", "Alpha", "Bravo"], view.Rows.Select(r => r.Item.Title));
    }
}
