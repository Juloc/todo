using Todo.Chores;

namespace Todo.Tests;

/// <summary>When a chore is due next (docs/ARCHITECTURE.md, section 4): pure logic, so every case is one line (TEST-01).</summary>
public class RecurrenceTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static DateOnly? N(string? s) => s is null ? null : DateOnly.Parse(s);
    private const int Mon = 1, Thu = 8;

    [Theory]
    // never done: the first day
    [InlineData(7, "day", "2026-11-30", null, null, "2026-11-30")]
    // 7 days after the last time, early or late
    [InlineData(7, "day", "2026-11-01", "2026-11-20", "2026-11-25", "2026-11-27")]
    [InlineData(7, "day", "2026-11-01", "2026-11-29", "2026-11-25", "2026-12-06")]
    [InlineData(2, "week", "2026-11-01", "2026-11-29", null, "2026-12-13")]
    // months clamp to the last day of a short month
    [InlineData(1, "month", "2026-01-01", "2027-01-31", null, "2027-02-28")]
    public void After_counts_from_the_last_completion(int n, string unit, string starts, string? lastDone, string? lastDue, string expected) =>
        Assert.Equal(D(expected), Recurrence.Next(new Rule("after", n, unit, 0), D(starts), N(lastDone), N(lastDue)));

    [Theory]
    // a rhythm of 14 days from Monday 30 Nov: a late completion does not shift it
    [InlineData(14, "day", "2026-11-30", null, null, "2026-11-30")]
    [InlineData(14, "day", "2026-11-30", "2026-12-03", "2026-11-30", "2026-12-14")]
    // done early (on the Sunday before) for the Monday: that Monday is settled, the next is two weeks on
    [InlineData(2, "week", "2026-11-30", "2026-11-29", "2026-11-30", "2026-12-14")]
    // overdue for three rhythm days: due once, then the next day of the rhythm after the completion
    [InlineData(7, "day", "2026-11-02", "2026-11-29", "2026-11-09", "2026-11-30")]
    // a start in the future waits
    [InlineData(7, "day", "2027-01-04", "2026-11-29", null, "2027-01-04")]
    // months keep the day of the start after a short month
    [InlineData(1, "month", "2027-01-31", "2027-02-28", "2027-02-28", "2027-03-31")]
    public void Every_keeps_its_rhythm(int n, string unit, string starts, string? lastDone, string? lastDue, string expected) =>
        Assert.Equal(D(expected), Recurrence.Next(new Rule("every", n, unit, 0), D(starts), N(lastDone), N(lastDue)));

    [Theory]
    // Mondays and Thursdays from Sunday 29 Nov: the first is Monday 30 Nov
    [InlineData(1, Mon | Thu, "2026-11-29", null, null, "2026-11-30")]
    [InlineData(1, Mon | Thu, "2026-11-29", "2026-11-30", "2026-11-30", "2026-12-03")]
    [InlineData(1, Mon | Thu, "2026-11-29", "2026-12-03", "2026-12-03", "2026-12-07")]
    // every second week: the week of the start counts, the next one is skipped
    [InlineData(2, Mon, "2026-11-30", "2026-11-30", "2026-11-30", "2026-12-14")]
    // done late on a Friday for the Thursday: the next Monday
    [InlineData(1, Mon | Thu, "2026-11-29", "2026-12-04", "2026-12-03", "2026-12-07")]
    public void Weekdays_come_on_their_days(int n, int days, string starts, string? lastDone, string? lastDue, string expected) =>
        Assert.Equal(D(expected), Recurrence.Next(new Rule("weekdays", n, "week", days), D(starts), N(lastDone), N(lastDue)));

    [Fact]
    public void A_start_in_the_future_postpones_also_a_chore_with_history() =>
        Assert.Equal(D("2027-01-10"), Recurrence.Next(new Rule("after", 7, "day", 0), D("2027-01-10"), D("2026-11-20"), null));

    [Theory]
    [InlineData("2026-11-30", 0)]   // Monday
    [InlineData("2026-12-03", 3)]   // Thursday
    [InlineData("2026-11-29", 6)]   // Sunday: .NET counts it as 0, the bits as the last day of the week
    public void Weeks_start_on_monday(string day, int bit) => Assert.Equal(bit, Recurrence.DayBit(D(day)));

    [Theory]
    [InlineData("2026-11-28", false, "overdue")]
    [InlineData("2026-11-29", false, "due")]
    [InlineData("2026-12-06", false, "soon")]
    [InlineData("2026-12-07", false, "later")]
    [InlineData("2026-11-01", true, "paused")]
    public void The_state_follows_the_due_day(string due, bool paused, string expected) =>
        Assert.Equal(expected, Recurrence.StateOf(D(due), D("2026-11-29"), paused));
}

/// <summary>The numbers come from the history only (scope rule 2).</summary>
public class ChoreStatsTests
{
    private static readonly DateOnly Today = DateOnly.Parse("2026-11-29");
    private static DateOnly Ago(int days) => Today.AddDays(-days);

    [Fact]
    public void Counts_include_today_and_end_at_the_edge_of_the_window()
    {
        DateOnly[] days = [Today, Today, Ago(29), Ago(30), Ago(89), Ago(90), Ago(364), Ago(365), Today.AddDays(1)];
        Assert.Equal(3, ChoreStats.CountIn(days, Today, 30));
        Assert.Equal(5, ChoreStats.CountIn(days, Today, 90));
        Assert.Equal(7, ChoreStats.CountIn(days, Today, 365));
    }

    [Fact]
    public void The_usual_gap_is_the_median_and_one_long_break_does_not_move_it()
    {
        Assert.Null(ChoreStats.UsualGap([Today], Today));
        Assert.Null(ChoreStats.UsualGap([Today, Today], Today));
        Assert.Null(ChoreStats.UsualGap([Ago(7), Today], Today));                  // one gap is too little to call usual
        // gaps 7, 7, 8, 60: the median is 7.5, the mean would be 20.5
        Assert.Equal(7.5, ChoreStats.UsualGap([Ago(82), Ago(22), Ago(14), Ago(7), Today], Today));
        Assert.Equal(7, ChoreStats.UsualGap([Ago(21), Ago(14), Ago(7), Today], Today));
    }

    [Fact]
    public void The_gap_rests_on_the_last_ten_gaps_and_reaches_back_three_years()
    {
        // a yearly chore: three years of it
        Assert.Equal(365, ChoreStats.UsualGap([Ago(730), Ago(365), Today], Today));
        // a daily habit for the last 10 days, after a year of every 30 days: only the present habit counts
        var days = Enumerable.Range(0, 11).Select(Ago).Concat(Enumerable.Range(1, 10).Select(i => Ago(10 + 30 * i))).ToList();
        Assert.Equal(1, ChoreStats.UsualGap(days, Today));
    }

    [Fact]
    public void Months_are_the_last_twelve_with_the_current_one_last()
    {
        var months = ChoreStats.PerMonth([Today, Ago(1), DateOnly.Parse("2025-12-31"), DateOnly.Parse("2025-12-01"), DateOnly.Parse("2025-11-30")], Today);
        Assert.Equal(12, months.Count);
        Assert.Equal((DateOnly.Parse("2025-12-01"), 2), months[0]);
        Assert.Equal((DateOnly.Parse("2026-11-01"), 2), months[11]);
    }
}
