using Todo.Logic;

namespace Todo.Tests;

/// <summary>The pure rule of the day buttons of the item form.</summary>
public class RowLogicTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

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
