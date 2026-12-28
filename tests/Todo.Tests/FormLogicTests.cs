using Base.Ui;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Todo.Logic;
using Todo.Components;
using Todo.Pages;

namespace Todo.Tests;

/// <summary>The pure rules of the item form: the one "Für wen?" mapped onto the old fields, the chore's first day, and the history line (F32).</summary>
public class FormLogicTests
{
    private static readonly Guid Sam = Guid.Parse("00000000-0000-7000-8000-0000000000a1"), Alex = Guid.Parse("00000000-0000-7000-8000-0000000000a2");
    private static readonly DateOnly Today = new(2026, 12, 12);

    private static FormData Post(params (string Name, string[] Values)[] fields) =>
        new(new FormCollection(fields.ToDictionary(f => f.Name, f => new StringValues(f.Values))));

    private static (string, string[]) F(string name, params string[] values) => (name, values);

    [Fact]
    public void The_window_reads_its_fields_once_and_names_what_is_no_number_day_or_time()
    {
        var t = TaskForm.Read(Post(F("title", "x"), F("due", "2026-12-20"), F("time", "9:05"), F("repeat", "own"), F("n", "3"), F("unit", "week"), F("wd", "1", "4"), F("star", "1"), F("flip", "1"),
            F("s0", "a"), F("s1", " "), F("s2", "b"), F("t0", "c")), null);
        Assert.Equal((new DateOnly(2026, 12, 20), new TimeOnly(9, 5), 3, 9, false), (t.Due, t.Time, t.Every, t.WeekDays, t.Star));
        Assert.Equal(["a", "b", "c"], t.Steps);
        Assert.Empty(t.Bad);
        Assert.Equal(["minutes", "due", "time"], TaskForm.Read(Post(F("minutes", "x"), F("due", "soon"), F("time", "late")), null).Bad.OrderBy(b => b == "minutes" ? 0 : b == "due" ? 1 : 2));
    }

    [Fact]
    public void The_chooser_starts_on_what_the_item_is()
    {
        Assert.Equal("household", ForWhom.Start(true, null, false));
        Assert.Equal("mine", ForWhom.Start(false, null, false));
        Assert.Equal("mine:" + Sam.ToString("D"), ForWhom.Start(false, Sam, false));
        Assert.Equal("mine-rota", ForWhom.Start(false, null, true));
        Assert.Equal(Sam.ToString("D"), ForWhom.Start(true, Sam, false));
        Assert.Equal("rota", ForWhom.Start(true, Sam, true));
    }

    [Fact]
    public void The_history_line_never_pairs_a_day_with_zero_times()
    {
        Assert.Null(HistoryLine.Of(null, 0));
        Assert.Null(HistoryLine.Of(Today, 0));
        Assert.Equal(Today, HistoryLine.Of(Today, 3));
    }
}
