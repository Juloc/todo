using Todo.Components;
using Todo.Data;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>The columns of the lists (pure): by day with the week ending on Sunday, by area, by person; what was done last.</summary>
public class BoardGroupTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly Guid Me = Guid.NewGuid();
    private static int _made;

    private static BoardRow Row(string title, string? due, string? today = null, Guid? area = null, Guid? person = null, string? time = null, int priority = 2, bool done = false)
    {
        var item = new ItemRow(Guid.NewGuid(), title, person is null, null, null, null, null, due is null ? null : D(due), null, done ? "done" : "open", false, 1, null, null, Time: time is null ? null : TimeOnly.Parse(time), Priority: priority);
        var late = due is { } d && today is { } t && D(d) < D(t) ? D(t).DayNumber - D(d).DayNumber : 0;
        var completion = done ? new CompletionRow(Guid.NewGuid(), item.Id, title, D(due!), DateTimeOffset.UnixEpoch, null, null, null, "tap") : null;
        return new BoardRow(item, due is null ? null : D(due), late, completion, area, person, null, DateTimeOffset.UnixEpoch.AddSeconds(Interlocked.Increment(ref _made)));
    }

    private static BoardGroup[] Day(string today, string view, params BoardRow[] rows) => BoardGroups.Of(rows, GroupBy.Day, view, D(today), D(today), false, [], [], Me);

    private static string Shape(BoardGroup[] groups) => string.Join(" | ", groups.Select(g => g.Kind + ":" + string.Join(",", g.Rows.Select(r => r.Item.Title))));

    [Fact]
    public void Today_and_tomorrow_stand_also_when_empty()
    {
        var groups = Day("2026-12-09", "today");
        Assert.Equal([GroupKind.Today, GroupKind.Tomorrow], groups.Select(g => g.Kind));
        Assert.Equal([D("2026-12-09"), D("2026-12-10")], groups.Select(g => g.AddDay!.Value));
        Assert.Empty(Day("2026-12-09", "all"));
    }

    [Fact]
    public void On_a_Wednesday_the_week_ends_on_Sunday_and_the_next_one_follows()
    {
        var groups = Day("2026-12-09", "all",
            Row("late", "2026-12-08", "2026-12-09"), Row("today", "2026-12-09"), Row("tomorrow", "2026-12-10"), Row("sunday", "2026-12-13"), Row("monday", "2026-12-14"), Row("next sunday", "2026-12-20"), Row("after", "2026-12-21"), Row("some time", null));
        Assert.Equal("Late:late | Today:today | Tomorrow:tomorrow | Week:sunday | NextWeek:monday,next sunday | Later:after | NoDay:some time", Shape(groups));
        Assert.Equal(D("2026-12-13"), groups.Single(g => g.Kind == GroupKind.Week).AddDay);
        Assert.Equal(D("2026-12-14"), groups.Single(g => g.Kind == GroupKind.NextWeek).AddDay);
    }

    [Fact]
    public void On_a_Sunday_nothing_is_left_of_this_week()
    {
        Assert.Equal("Today:a | Tomorrow:b | NextWeek:c | Later:d", Shape(Day("2026-12-13", "all", Row("a", "2026-12-13"), Row("b", "2026-12-14"), Row("c", "2026-12-20"), Row("d", "2026-12-21"))));
    }

    [Fact]
    public void On_a_Monday_the_week_runs_to_the_Sunday_six_days_on()
    {
        Assert.Equal("Today:a | Week:b | NextWeek:c", Shape(Day("2026-12-14", "all", Row("a", "2026-12-14"), Row("b", "2026-12-20"), Row("c", "2026-12-21"))));
    }

    [Fact]
    public void A_month_end_is_an_ordinary_day()
    {
        var groups = Day("2026-12-31", "all", Row("a", "2026-12-31"), Row("b", "2027-01-01"), Row("c", "2027-01-03"), Row("d", "2027-01-04"));
        Assert.Equal("Today:a | Tomorrow:b | Week:c | NextWeek:d", Shape(groups));
        Assert.Equal(D("2027-01-03"), BoardGroups.Sunday(D("2026-12-31")));
    }

    [Fact]
    public void Demnaechst_gives_each_of_the_first_six_days_a_column()
    {
        var groups = Day("2026-12-09", "next", Row("t", "2026-12-10"), Row("fri", "2026-12-11"), Row("sixth", "2026-12-15"), Row("seventh", "2026-12-16"), Row("far", "2027-02-01"));
        Assert.Equal("Tomorrow:t | Day:fri | Day:sixth | NextWeek:seventh | Later:far", Shape(groups));
    }

    [Fact]
    public void In_a_column_day_then_time_first_then_priority_then_the_order_made()
    {
        var groups = Day("2026-12-09", "all",
            Row("b", "2026-12-09") with { Made = DateTimeOffset.UnixEpoch }, Row("a", "2026-12-09") with { Made = DateTimeOffset.UnixEpoch.AddDays(1) }, Row("first", "2026-12-09", priority: 1), Row("nine", "2026-12-09", time: "09:00"), Row("eight", "2026-12-09", time: "08:00"));
        Assert.Equal("Today:eight,nine,first,b,a", Shape(groups));
    }

    [Fact]
    public void Another_day_is_one_column_and_done_is_always_last()
    {
        var rows = new[] { Row("done", "2026-12-20", done: true), Row("due", "2026-12-20") };
        var groups = BoardGroups.Of(rows, GroupBy.Day, "today", D("2026-12-09"), D("2026-12-20"), false, [], [], Me);
        Assert.Equal("Day:due | Done:done", Shape(groups));
    }

    [Fact]
    public void By_area_in_the_areas_order_without_one_last()
    {
        var (garden, car) = (Guid.NewGuid(), Guid.NewGuid());
        BoardArea[] areas = [new(garden, "Garden", "home", true), new(car, "Car", "home", true)];
        var groups = BoardGroups.Of([Row("c", null, area: car), Row("n", null), Row("g", null, area: garden), Row("x", "2026-12-09", area: car, done: true)], GroupBy.Area, "all", D("2026-12-09"), D("2026-12-09"), false, areas, [], Me);
        Assert.Equal("Area:g | Area:c | NoArea:n | Done:x", Shape(groups));
    }

    [Fact]
    public void The_first_ten_people_have_ten_colours()
    {
        var tones = Enumerable.Range(0, 10).Select(Columns.Tone).ToArray();
        Assert.Equal([1, 6, 3, 5, 0, 4, 2, 8, 7, 9], tones);
        Assert.Equal(10, tones.Distinct().Count());
    }

    [Fact]
    public void By_person_me_first_and_the_household_last()
    {
        var ann = Guid.NewGuid();
        PersonRow[] people = [new(ann, "Ann"), new(Me, "Zed")];
        var groups = BoardGroups.Of([Row("h", null), Row("a", null, person: ann), Row("m", null, person: Me)], GroupBy.Person, "all", D("2026-12-09"), D("2026-12-09"), false, [], people, Me);
        Assert.Equal("Person:m | Person:a | Household:h", Shape(groups));
    }
}
