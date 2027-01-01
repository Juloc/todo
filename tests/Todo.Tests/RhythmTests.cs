using System.Net;
using Todo.Data;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>The one line of a repeat: what is written into its field, the n-th weekday of a month, and the words of it.</summary>
public class RhythmTests
{
    private static readonly DateOnly Today = new(2027, 1, 1);          // a Friday

    [Theory]
    [InlineData("alle 5 Tage", "5-day", null)]
    [InlineData("jeden zweiten Montag", "2-week-1", "2027-01-04")]
    [InlineData("every 3 weeks", "3-week", null)]
    [InlineData("am 1. jedes Monats", "1-month", "2027-01-01")]
    [InlineData("am ersten Montag", "1-month-8", "2027-01-04")]
    [InlineData("jeden letzten Freitag im Monat", "1-month-44", "2027-01-29")]
    [InlineData("every second tuesday of the month", "1-month-17", "2027-01-12")]
    [InlineData("alle 2 Jahre", "24-month", null)]
    [InlineData("alle 2 Monate am ersten Montag", "2-month-8", "2027-01-04")]
    [InlineData("alle 3 Monate am letzten Freitag", "3-month-44", "2027-01-29")]
    [InlineData("every 3 months on the last Friday", "3-month-44", "2027-01-29")]
    public void A_written_repeat_is_read(string said, string line, string? start)
    {
        var got = Rhythm.Read(said, Today)!.Value;
        Assert.Equal((line, start, ""), (got.Line.Text(), got.Start?.ToString("yyyy-MM-dd"), got.Left));
    }

    [Theory]
    [InlineData("alle 5 Tage um 18 Uhr", "um 18 Uhr")]
    [InlineData("alle 2 Monate am 5.", "am 5.")]
    [InlineData("jede Woche außer im Sommer", "außer im Sommer")]
    public void What_is_not_understood_is_named_and_not_dropped(string said, string left) => Assert.Equal(left, Rhythm.Read(said, Today)!.Value.Left);

    [Fact]
    public void A_month_by_weekday_stays_on_it()
    {
        var rule = new Rule("every", 1, "month", Recurrence.NthCode(1, 0));
        var start = new DateOnly(2027, 1, 4);
        Assert.Equal(new DateOnly(2027, 2, 1), Recurrence.Next(rule, start, start, start));
        Assert.Equal(new DateOnly(2027, 3, 1), Recurrence.Next(rule, start, new(2027, 2, 1), new(2027, 2, 1)));
    }

    [Fact]
    public async Task The_window_takes_the_written_field_without_script_and_the_month_by_weekday()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync("/items/new", token, ("title", "Mow"), ("kind", "task"), ("repeat", "once"), ("say", "am ersten Montag"), ("who", "mine"), ("who0", "mine"), ("priority", "2"))).StatusCode);
        Assert.Equal("every 1 month 8 1", await kit.SqlAsync("select concat_ws(' ', rule_kind, rule_n, rule_unit, rule_days, extract(isodow from starts_on)) from item where title = 'Mow'"));
        Assert.Equal("\"say\"", await kit.SqlAsync("select value::text from user_settings where key = 'rhythm_way'"));

        var read = await (await kit.Client.SendAsync(kit.Get("/repeat/read?say=alle%205%20Tage", token))).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("data-n=\"5\"", read);
        Assert.Contains("data-unit=\"day\"", read);
    }
}
