using Todo.Logic;
using Xunit;

namespace Todo.Tests;

public sealed class HeadCountTests
{
    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, true, false, false, true)]
    [InlineData(false, false, true, false, true)]
    [InlineData(false, false, false, true, true)]
    public void A_filter_or_a_search_narrows_the_list(bool area, bool label, bool kind, bool search, bool expected) => Assert.Equal(expected, HeadCount.Narrowed(area, label, kind, search));

    [Fact]
    public void The_shown_rows_carry_a_plus_when_the_list_goes_on()
    {
        Assert.Equal("2", HeadCount.Shown(2, false));
        Assert.Equal("50+", HeadCount.Shown(50, true));
    }
}
