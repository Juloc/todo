using Todo.Logic;

namespace Todo.Tests;

/// <summary>Where the last tidy stands (ReadTidyState); the Google numbers are in <see cref="TidyGoogleTests"/>.</summary>
public class TidyStateTests
{
    [Theory]
    [InlineData("2026-12-24", "2026-12-23T23:00:00Z")]
    [InlineData("2026-07-24", "2026-07-23T22:00:00Z")]
    public void A_day_begins_at_midnight_of_the_persons_zone(string day, string instant) =>
        Assert.Equal(DateTimeOffset.Parse(instant), Days.StartOf(DateOnly.Parse(day), TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")));

    [Fact]
    public async Task The_newest_run_of_today_with_something_not_taken_back()
    {
        await using var t = await TidyKit.StartAsync();
        Assert.Null((await t.StateAsync(t.Anna)).Run);
        var a = await t.TaskAsync(t.Anna.Id, 3);
        var b = await t.TaskAsync(t.Anna.Id, 3);
        Guid first = Guid.CreateVersion7(), second = Guid.CreateVersion7();
        await t.ApplyAsync(t.Anna, first, 1, (a, "today"));
        await t.ApplyAsync(t.Anna, second, 1, (b, "today"));
        var state = await t.StateAsync(t.Anna);
        Assert.Equal((second, 1, 0, 0, 0), (state.Run!.Value, state.Changed, state.Google, state.Waiting, state.Refused));
        Assert.Null((await t.StateAsync(t.Ben)).Run);
        await t.UndoAsync(t.Anna, second);
        Assert.Equal(first, (await t.StateAsync(t.Anna)).Run);
        // yesterday's run is not shown any more, and can still be taken back
        await t.Kit.SqlAsync("update tidy_run set last_at = now() - interval '24 hours'");
        Assert.Null((await t.StateAsync(t.Anna)).Run);
        Assert.Equal(1, (await t.UndoAsync(t.Anna, first)).Value.Undone);
    }
}
