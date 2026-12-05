using Todo.Logic;

namespace Todo.Tests;

/// <summary>Quick capture, pure (docs/DECISIONS.md, 2026-12-04): what a line names, and what stays in the title.</summary>
public class CaptureTests
{
    private static readonly DateOnly Today = new(2026, 12, 7);          // a Monday
    private static readonly Guid Home = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Mine = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid Anna = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid Ben = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly CaptureArea[] Areas = [new(Home, "Living room", true), new(Mine, "Garden", false)];
    private static readonly CapturePerson[] People = [new(Anna, "Anna"), new(Ben, "Ben Berg")];

    private static Captured P(string text) => Capture.Parse(text, Today, Areas, People);

    [Fact]
    public void A_plain_line_is_the_title()
    {
        var c = P("  Buy   milk ");
        Assert.Equal(new Captured("Buy milk", null, null, null), c);
    }

    [Fact]
    public void An_area_is_matched_by_name_without_regard_to_case_and_may_have_several_words()
    {
        Assert.Equal(Home, P("Dust #living room").AreaId);
        Assert.Equal("Dust", P("Dust #LIVING ROOM").Title);
        Assert.Equal(Mine, P("#garden water the plants").AreaId);
    }

    [Fact]
    public void An_unknown_area_or_person_stays_in_the_title()
    {
        var c = P("Call #work @Carl");
        Assert.Equal("Call #work @Carl", c.Title);
        Assert.Null(c.AreaId);
        Assert.Null(c.PersonId);
    }

    [Fact]
    public void A_person_is_matched_by_name_and_makes_a_household_area_the_only_one_that_counts()
    {
        var c = P("Mow the lawn @anna #garden");
        Assert.Equal(Anna, c.PersonId);
        Assert.Null(c.AreaId);
        Assert.Equal("Mow the lawn #garden", c.Title);
        Assert.Equal(Ben, P("@Ben Berg takes out the bins #living room").PersonId);
        Assert.Equal(Home, P("@Ben Berg takes out the bins #living room").AreaId);
    }

    [Theory]
    [InlineData("Pay rent today", "2026-12-07")]
    [InlineData("Pay rent heute", "2026-12-07")]
    [InlineData("Pay rent tomorrow", "2026-12-08")]
    [InlineData("Pay rent morgen", "2026-12-08")]
    [InlineData("Pay rent monday", "2026-12-14")]          // never today: the next Monday
    [InlineData("Pay rent Freitag", "2026-12-11")]
    [InlineData("Pay rent sunday", "2026-12-13")]
    [InlineData("Pay rent 24.12.", "2026-12-24")]
    [InlineData("Pay rent 3.1.", "2027-01-03")]
    [InlineData("Pay rent 7.12.", "2026-12-07")]
    [InlineData("Pay rent 2027-02-28", "2027-02-28")]
    [InlineData("Pay rent 29.2.", "2028-02-29")]
    public void A_day_word_gives_the_day_and_leaves_the_rest(string text, string day)
    {
        var c = P(text);
        Assert.Equal(DateOnly.ParseExact(day, "yyyy-MM-dd"), c.Day);
        Assert.Equal("Pay rent", c.Title);
    }

    [Theory]
    [InlineData("Pay rent 31.2.")]
    [InlineData("Pay rent 2026-13-40")]
    [InlineData("Pay rent 24.12")]
    [InlineData("Pay rent mon")]
    public void Anything_that_is_no_day_stays_in_the_title(string text)
    {
        var c = P(text);
        Assert.Null(c.Day);
        Assert.Equal(text, c.Title);
    }

    [Fact]
    public void Only_the_first_mark_of_each_kind_counts()
    {
        var c = P("Plan tomorrow friday #garden #living room");
        Assert.Equal(Today.AddDays(1), c.Day);
        Assert.Equal("Plan friday #living room", c.Title);
        Assert.Equal(Mine, c.AreaId);
    }

    [Fact]
    public void A_line_of_marks_only_has_an_empty_title()
    {
        Assert.Equal("", P("#garden morgen").Title);
        Assert.Equal("", P("").Title);
        Assert.Equal("", Capture.Parse(null, Today, [], []).Title);
    }
}
