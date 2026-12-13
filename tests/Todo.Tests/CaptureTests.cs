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

    // ----- time of day and repeats -----

    [Theory]
    [InlineData("Call 18:00", 18, 0)]
    [InlineData("Call 18 Uhr", 18, 0)]
    [InlineData("Call 18:30 Uhr", 18, 30)]
    [InlineData("Call um 18:30", 18, 30)]
    [InlineData("Call um 7 Uhr", 7, 0)]
    [InlineData("Call 6pm", 18, 0)]
    [InlineData("Call at 6:30pm", 18, 30)]
    [InlineData("Call 6 pm", 18, 0)]
    [InlineData("Call 12am", 0, 0)]
    [InlineData("Call 12pm", 12, 0)]
    [InlineData("Call 7:05", 7, 5)]
    public void A_time_of_day_is_understood_and_leaves_the_title_alone(string line, int hour, int minute)
    {
        var c = P(line);
        Assert.Equal(new TimeOnly(hour, minute), c.Time);
        Assert.Equal("Call", c.Title);
    }

    [Fact]
    public void Weekday_names_of_a_repeat_follow_the_language_of_its_word()
    {
        Assert.Equal(new CaptureRepeat("weekdays", 1, "week", 64), P("Bins jeden So").Repeat);
        Assert.Equal(new CaptureRepeat("weekdays", 1, "week", 64), P("Bins every sun").Repeat);
        Assert.Null(P("Bins every Mo").Repeat);
        Assert.Null(P("Bins jeden Mon").Repeat);
    }

    [Fact]
    public void The_German_am_after_a_number_stays_in_the_title()
    {
        var c = P("Treffen um 3 am Bahnhof");
        Assert.Equal("Treffen um 3 am Bahnhof", c.Title);
        Assert.Null(c.Day);
        Assert.Equal(new TimeOnly(3, 0), P("Treffen um 3am Bahnhof").Time);        // the joined form is still a.m.
    }

    [Theory]
    [InlineData("Buy 18 eggs")]
    [InlineData("Room 24:00")]
    [InlineData("Call 18:75")]
    [InlineData("Call 13pm")]
    [InlineData("Call 0am")]
    [InlineData("Version 2.10")]
    [InlineData("Call um den Block")]
    [InlineData("Call 6:3")]
    [InlineData("Treffen um 3 am Bahnhof")]
    public void Something_that_is_not_a_time_stays_in_the_title(string line)
    {
        var c = P(line);
        Assert.Null(c.Time);
        Assert.Equal(line, c.Title);
    }

    [Fact]
    public void A_German_am_before_a_day_invents_no_time()
    {
        // "10" may be a count, so no 10:00 is guessed (LOGIC-4); "Montag" is still read as the day
        var c = P("Abholen 10 am Montag");
        Assert.Null(c.Time);
        Assert.Equal(DayOfWeek.Monday, c.Day!.Value.DayOfWeek);
        Assert.Equal("Abholen 10", c.Title);      // the "am" before the taken day goes with it
        Assert.Equal("Treffen am Bahnhof", P("Treffen am Bahnhof").Title);      // an "am" that is not before a day stays
        Assert.Equal("Treffen", P("Treffen am Montag").Title);
        Assert.Equal(new TimeOnly(6, 0), P("Wecker 6am").Time);      // "6am" is still a time
    }

    [Fact]
    public void A_time_alone_means_today_and_with_a_day_it_goes_with_that_day()
    {
        Assert.Equal(Today, P("Call 18:00").Day);
        Assert.Equal(Today.AddDays(4), P("Call friday 18:00").Day);
        Assert.Equal(new TimeOnly(18, 0), P("Call friday 18:00").Time);
        Assert.Null(P("Water täglich 18:00").Day);          // a repeat has its own first day
    }

    [Theory]
    [InlineData("Water täglich", "every", 1, "day")]
    [InlineData("Water daily", "every", 1, "day")]
    [InlineData("Water jeden Tag", "every", 1, "day")]
    [InlineData("Water every day", "every", 1, "day")]
    [InlineData("Water wöchentlich", "every", 1, "week")]
    [InlineData("Water weekly", "every", 1, "week")]
    [InlineData("Water jede Woche", "every", 1, "week")]
    [InlineData("Water every week", "every", 1, "week")]
    [InlineData("Water monatlich", "every", 1, "month")]
    [InlineData("Water monthly", "every", 1, "month")]
    [InlineData("Water jeden Monat", "every", 1, "month")]
    [InlineData("Water alle 3 Tage", "every", 3, "day")]
    [InlineData("Water every 3 days", "every", 3, "day")]
    [InlineData("Water alle 2 Wochen", "every", 2, "week")]
    [InlineData("Water every 2 weeks", "every", 2, "week")]
    [InlineData("Water alle 6 Monate", "every", 6, "month")]
    [InlineData("Water every 6 months", "every", 6, "month")]
    public void A_repeat_in_german_or_english_makes_a_rhythm_and_leaves_the_title_alone(string line, string comes, int n, string unit)
    {
        var c = P(line);
        Assert.Equal(new CaptureRepeat(comes, n, unit, 0), c.Repeat);
        Assert.Equal("Water", c.Title);
        Assert.Null(c.Day);
    }

    [Theory]
    [InlineData("Bins jeden Montag", 1)]
    [InlineData("Bins every monday", 1)]
    [InlineData("Bins jeden Mo und Do", 1 | 8)]
    [InlineData("Bins every mon and thu", 1 | 8)]
    [InlineData("Bins jeden Mo, Mi und Fr", 1 | 4 | 16)]
    [InlineData("Bins every Sat & Sun", 32 | 64)]
    [InlineData("Bins jeden Dienstag, Donnerstag", 2 | 8)]
    public void A_repeat_on_weekdays_makes_a_weekday_rule(string line, int bits)
    {
        var c = P(line);
        Assert.Equal(new CaptureRepeat("weekdays", 1, "week", bits), c.Repeat);
        Assert.Equal("Bins", c.Title);
        Assert.Null(c.Day);          // the weekday names of the repeat are not a day word
    }

    [Theory]
    [InlineData("Every time I forget")]
    [InlineData("jeden Abend Kaffee")]
    [InlineData("alle Tage")]
    [InlineData("alle 3 Autos")]
    [InlineData("every 0 days")]
    [InlineData("every 400 days")]
    [InlineData("jeden und")]
    [InlineData("Check tyres every so often")]
    [InlineData("Check tyres every do it")]
    public void A_word_that_only_looks_like_a_repeat_stays_in_the_title(string line)
    {
        var c = P(line);
        Assert.Null(c.Repeat);
        Assert.Equal(line, c.Title);
    }

    [Fact]
    public void All_marks_together_leave_only_the_title_and_a_stray_connector_stays()
    {
        var c = P("Mow the lawn #garden jeden Mo und Do um 18:30");
        Assert.Equal("Mow the lawn", c.Title);
        Assert.Equal(Mine, c.AreaId);
        Assert.Equal(new CaptureRepeat("weekdays", 1, "week", 1 | 8), c.Repeat);
        Assert.Equal(new TimeOnly(18, 30), c.Time);
        Assert.Equal("Salz und Pfeffer und", P("Salz und Pfeffer jeden Mo und").Title);          // a connector with no weekday after it is not part of the repeat
        Assert.Equal("Tee und", P("Tee und jeden Montag").Title);
    }

    [Fact]
    public void A_repeat_and_a_day_word_both_count()
    {
        var c = P("Water every 3 days tomorrow");
        Assert.Equal(new CaptureRepeat("every", 3, "day", 0), c.Repeat);
        Assert.Equal(Today.AddDays(1), c.Day);
    }

    // ---- labels, people with + and priorities (docs/PLAN-daily-use.md, slice D) ----

    private static readonly Guid Errands = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid Phone = Guid.Parse("00000000-0000-0000-0000-0000000000c2");
    private static readonly Guid Waiting = Guid.Parse("00000000-0000-0000-0000-0000000000c3");
    private static readonly Guid GardenLabel = Guid.Parse("00000000-0000-0000-0000-0000000000c4");
    private static readonly CaptureLabel[] Labels = [new(Errands, "Errands"), new(Phone, "Phone"), new(Waiting, "Waiting for reply"), new(GardenLabel, "Garden"), new(Guid.Parse("00000000-0000-0000-0000-0000000000c5"), "Anna")];

    private static Captured L(string text) => Capture.Parse(text, Today, Areas, People, Labels);

    [Fact]
    public void A_label_is_matched_by_name_without_regard_to_case_and_leaves_the_title()
    {
        var c = L("Buy stamps @errands");
        Assert.Equal([Errands], c.LabelIds!);
        Assert.Equal("Buy stamps", c.Title);
        Assert.Null(c.PersonId);
    }

    [Fact]
    public void Several_labels_are_allowed_and_a_name_of_several_words_is_matched_as_a_whole()
    {
        var c = L("@Phone the plumber @waiting for reply @errands");
        Assert.Equal([Phone, Waiting, Errands], c.LabelIds!);
        Assert.Equal("the plumber", c.Title);
        Assert.Equal([Phone], L("@phone @PHONE x").LabelIds!);          // the same label twice is one
    }

    [Fact]
    public void A_plus_names_a_person_and_the_old_at_person_still_does_when_no_label_has_that_name()
    {
        var c = P("Mow the lawn +anna");
        Assert.Equal(Anna, c.PersonId);
        Assert.Equal("Mow the lawn", c.Title);
        Assert.Equal(Ben, L("Take out bins +Ben Berg @errands").PersonId);
        Assert.Equal([Errands], L("Take out bins +Ben Berg @errands").LabelIds!);
        var old = L("Mow the lawn @ben berg");          // no label "ben berg": the old way names the person
        Assert.Equal(Ben, old.PersonId);
        Assert.Null(old.LabelIds);
        Assert.Equal("Mow the lawn", old.Title);
    }

    [Fact]
    public void A_label_of_the_name_of_a_person_wins_over_the_old_at_person_and_the_person_is_then_named_with_a_plus()
    {
        var c = L("Call @anna +anna");
        Assert.NotNull(c.LabelIds);
        Assert.Equal(Anna, c.PersonId);
        Assert.Null(L("Call @anna").PersonId);          // @anna is the label "Anna"
        Assert.Single(L("Call @anna").LabelIds!);
    }

    [Theory]
    [InlineData("Fix the roof !1", 1, "Fix the roof")]
    [InlineData("!3 Sort the shed", 3, "Sort the shed")]
    [InlineData("Water !2 plants", 2, "Water plants")]
    public void A_priority_is_one_to_three(string text, int priority, string title)
    {
        var c = L(text);
        Assert.Equal(priority, c.Priority);
        Assert.Equal(title, c.Title);
    }

    [Fact]
    public void A_wrong_priority_and_the_second_one_stay_in_the_title()
    {
        Assert.Null(L("Fix !4 it").Priority);
        Assert.Equal("Fix !4 it", L("Fix !4 it").Title);
        var two = L("Fix !1 it !3");
        Assert.Equal(1, two.Priority);
        Assert.Equal("Fix it !3", two.Title);
        Assert.Null(P("Fix it").Priority);
    }

    [Fact]
    public void A_label_and_an_area_of_the_same_word_are_both_found_by_their_own_mark()
    {
        var c = L("Water the beds #garden @garden");
        Assert.Equal(Mine, c.AreaId);
        Assert.Equal([GardenLabel], c.LabelIds!);
        Assert.Equal("Water the beds", c.Title);
        Assert.Equal("Water @nothing", L("Water @nothing").Title);
    }

    [Fact]
    public void An_unknown_label_stays_in_the_title_when_no_person_has_the_name_either()
    {
        var c = L("Call @x about +y");
        Assert.Equal("Call @x about +y", c.Title);
        Assert.Null(c.LabelIds);
        Assert.Null(c.PersonId);
        Assert.Equal("Call @x", Capture.Parse("Call @x", Today, Areas, People).Title);          // the older four-argument call still works
    }
}
