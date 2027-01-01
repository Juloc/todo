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
    [InlineData("Pay rent do")]
    [InlineData("Pay rent sun")]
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

    [Theory]
    [InlineData("Bins jeden 2. Montag")]
    [InlineData("Bins jeden zweiten Montag")]
    [InlineData("Bins every 2nd monday")]
    [InlineData("Bins every second monday")]
    [InlineData("Bins every other monday")]
    public void Every_second_weekday_is_every_two_weeks_from_the_next_such_day(string line)
    {
        // on the Monday itself, the day before and the day after: a weekday name is never today
        foreach (var (today, start) in new[] { (Today, Today.AddDays(7)), (Today.AddDays(-1), Today), (Today.AddDays(1), Today.AddDays(7)) })
        {
            var c = Capture.Parse(line, today, Areas, People);
            Assert.Equal(new CaptureRepeat("every", 2, "week", 0), c.Repeat);
            Assert.Equal(start, c.Day);
            Assert.Equal("Bins", c.Title);
        }
    }

    [Theory]
    [InlineData("Bins jeden 3. Mo", 3)]
    [InlineData("Bins every 8th mon", 8)]
    public void A_larger_number_is_that_many_weeks(string line, int weeks)
    {
        var c = P(line);
        Assert.Equal(new CaptureRepeat("every", weeks, "week", 0), c.Repeat);
        Assert.Equal(Today.AddDays(7), c.Day);
        Assert.Equal("Bins", c.Title);
    }

    [Theory]
    [InlineData("Bins am 2. Montag im Monat")]
    [InlineData("Bins jeden 2. Montag im Monat")]
    [InlineData("Bins every 2nd monday of the month")]
    public void The_n_th_weekday_of_a_month_is_a_rule_by_that_weekday(string line)
    {
        var c = P(line);
        Assert.Equal(("Bins", new CaptureRepeat("every", 1, "month", 16)), (c.Title, c.Repeat));
    }

    [Theory]
    [InlineData("Bins jeden 9. Montag")]
    [InlineData("Bins jeden 2. Montag und Donnerstag")]
    public void A_phrase_no_rule_takes_is_no_rule_and_no_day(string line)
    {
        var c = P(line);
        Assert.Null(c.Repeat);
        if (!line.EndsWith("Donnerstag", StringComparison.Ordinal)) { Assert.Null(c.Day); Assert.Equal(line, c.Title); }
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

/// <summary>
/// The fixed list of sentences that measures the capture grammar (docs/PLAN-best-in-class.md, wave 1.1): German and English, the old cases and the Todoist words of wave 1. "Today" is Monday 2026-12-07.
/// Each row says what the line must give: the title that is left, the day, the time, the size in minutes, the repeat (<c>comes:n:unit:days</c>), the area, the labels, the person and the priority; null means "not named".
/// </summary>
public class CaptureSentenceList
{
    public sealed record Sentence(string Line, string Title, string? Day = null, string? Time = null, int? Size = null, string? Repeat = null, string? Area = null, string? Labels = null, string? Person = null, int? Prio = null);

    private static readonly DateOnly Today = new(2026, 12, 7);
    private static readonly Guid Home = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Mine = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly CaptureArea[] Areas = [new(Home, "Living room", true), new(Mine, "Garden", false)];
    private static readonly CapturePerson[] People = [new(Guid.Parse("00000000-0000-0000-0000-0000000000b1"), "Anna"), new(Guid.Parse("00000000-0000-0000-0000-0000000000b2"), "Ben Berg")];
    private static readonly CaptureLabel[] Labels = [new(Guid.Parse("00000000-0000-0000-0000-0000000000c1"), "Errands"), new(Guid.Parse("00000000-0000-0000-0000-0000000000c2"), "Phone")];

    public static readonly Sentence[] All =
    [
        // the old grammar
        new("Buy milk", "Buy milk"),
        new("Pay rent tomorrow", "Pay rent", Day: "2026-12-08"),
        new("Zahnarzt anrufen morgen 10 Uhr", "Zahnarzt anrufen", Day: "2026-12-08", Time: "10:00"),
        new("Müll raus am Freitag #Garden", "Müll raus", Day: "2026-12-11", Area: "Garden"),
        new("Call mum 6pm", "Call mum", Day: "2026-12-07", Time: "18:00"),
        new("Bins jeden Mo und Do um 18:30", "Bins", Time: "18:30", Repeat: "weekdays:1:week:9"),
        new("Bins every sun", "Bins", Repeat: "weekdays:1:week:64"),
        new("Pay rent alle 3 Tage", "Pay rent", Repeat: "every:3:day:0"),
        new("Water the plants täglich", "Water the plants", Repeat: "every:1:day:0"),
        new("Wäsche wöchentlich", "Wäsche", Repeat: "every:1:week:0"),
        new("Plan trip every month", "Plan trip", Repeat: "every:1:month:0"),
        new("Wasser alle 2 Wochen", "Wasser", Repeat: "every:2:week:0"),
        new("Pay rent 2026-12-24", "Pay rent", Day: "2026-12-24"),
        new("Treffen um 3 am Bahnhof", "Treffen um 3 am Bahnhof"),
        new("Water plants #nowhere @nobody", "Water plants #nowhere @nobody"),
        new("Buy 2 apples", "Buy 2 apples"),
        new("Meeting +Ben Berg 14:30 #Living room !1", "Meeting", Day: "2026-12-07", Time: "14:30", Area: "Living room", Person: "Ben Berg", Prio: 1),
        new("Call plumber @errands @phone !3 friday", "Call plumber", Day: "2026-12-11", Labels: "Errands,Phone", Prio: 3),
        new("Mow +anna #garden", "Mow #garden", Person: "Anna"),
        // short weekday names ("do", "so", "sun" only with a dot: they are words too)
        new("Zahnarzt anrufen Fr 10 Uhr", "Zahnarzt anrufen", Day: "2026-12-11", Time: "10:00"),
        new("Call bank fri 9am", "Call bank", Day: "2026-12-11", Time: "09:00"),
        new("Abholen Do. 15:00", "Abholen", Day: "2026-12-10", Time: "15:00"),
        new("Pay rent mo", "Pay rent", Day: "2026-12-14"),
        new("So schnell wie möglich", "So schnell wie möglich"),
        new("Do the dishes", "Do the dishes"),
        // size
        new("Fenster putzen 30min", "Fenster putzen", Size: 30),
        new("Fenster putzen 30 min", "Fenster putzen", Size: 30),
        new("Steuer 2h", "Steuer", Size: 120),
        new("Steuer 1,5 h", "Steuer", Size: 90),
        new("Steuer 1.5h", "Steuer", Size: 90),
        new("Bericht 90 Minuten", "Bericht", Size: 90),
        new("Bericht 2 Stunden", "Bericht", Size: 120),
        new("Write report 45 minutes", "Write report", Size: 45),
        new("Write report 2 hours", "Write report", Size: 120),
        new("Write report 601 min", "Write report 601 min"),
        new("Write report 0 min", "Write report 0 min"),
        new("Unterlagen 10 min heute", "Unterlagen", Day: "2026-12-07", Size: 10),
        new("Gift 24.12. 16:00 20min", "Gift", Day: "2026-12-24", Time: "16:00", Size: 20),
        new("Putzen am Montag 30min", "Putzen", Day: "2026-12-14", Size: 30),
        // workdays
        new("Sport werktags", "Sport", Repeat: "weekdays:1:week:31"),
        new("Standup weekdays 9am", "Standup", Time: "09:00", Repeat: "weekdays:1:week:31"),
        new("Standup every weekday 9:30", "Standup", Time: "09:30", Repeat: "weekdays:1:week:31"),
        new("Standup jeden Werktag um 9 Uhr", "Standup", Time: "09:00", Repeat: "weekdays:1:week:31"),
        new("Sport 1h werktags abends", "Sport", Time: "18:00", Size: 60, Repeat: "weekdays:1:week:31"),
        // a day of the month
        new("Miete jeden Monat am 1.", "Miete", Day: "2027-01-01", Repeat: "every:1:month:0"),
        new("Rent every month on the 1st", "Rent", Day: "2027-01-01", Repeat: "every:1:month:0"),
        new("Zähler ablesen jeden Monat am 15.", "Zähler ablesen", Day: "2026-12-15", Repeat: "every:1:month:0"),
        new("Pay rent every month on the 15th at 9am", "Pay rent", Day: "2026-12-15", Time: "09:00", Repeat: "every:1:month:0"),
        new("Rent every month on the 31st", "Rent", Day: "2026-12-31", Repeat: "every:1:month:0"),
        // every second week
        new("Gym every 2nd monday", "Gym", Day: "2026-12-14", Repeat: "every:2:week:0"),
        new("Müll jeden 2. Montag", "Müll", Day: "2026-12-14", Repeat: "every:2:week:0"),
        // the n-th weekday of a month is no rule: it stays in the title, its weekday is not a day
        new("Gym am 2. Montag im Monat", "Gym", Day: "2026-12-14", Repeat: "every:1:month:16"),
        new("Gym jeden Monat am 2. Montag", "Gym", Day: "2026-12-14", Repeat: "every:1:month:16"),
        new("Gym every month on the 2nd monday", "Gym", Day: "2026-12-14", Repeat: "every:1:month:16"),
        // parts of the day
        new("Blumen morgens", "Blumen", Day: "2026-12-07", Time: "08:00"),
        new("Mittagessen planen mittags", "Mittagessen planen", Day: "2026-12-07", Time: "12:00"),
        new("Müll rausbringen morgen abends", "Müll rausbringen", Day: "2026-12-08", Time: "18:00"),
        new("Call Anna in the morning", "Call Anna", Day: "2026-12-07", Time: "08:00"),
        new("Email Bob in the evening tomorrow", "Email Bob", Day: "2026-12-08", Time: "18:00"),
        new("Lunch at noon friday", "Lunch", Day: "2026-12-11", Time: "12:00"),
        new("Pills every morning", "Pills every morning"),
        new("Bring snacks every 2 weeks tomorrow", "Bring snacks", Day: "2026-12-08", Repeat: "every:2:week:0"),
    ];

    public static TheoryData<int> Rows()
    {
        var d = new TheoryData<int>();
        for (var i = 0; i < All.Length; i++) d.Add(i);
        return d;
    }

    [Fact]
    public void The_list_has_at_least_forty_sentences() => Assert.True(All.Length >= 40);

    [Theory]
    [MemberData(nameof(Rows))]
    public void Each_sentence_gives_what_the_list_says(int row)
    {
        var s = All[row];
        var c = Capture.Parse(s.Line, Today, Areas, People, Labels);
        Assert.Equal(s.Title, c.Title);
        Assert.Equal(s.Day, c.Day?.ToString("yyyy-MM-dd"));
        Assert.Equal(s.Time, c.Time?.ToString("HH:mm"));
        Assert.Equal(s.Size, c.Minutes);
        Assert.Equal(s.Repeat, c.Repeat is { } r ? $"{r.Comes}:{r.N}:{r.Unit}:{r.Days}" : null);
        Assert.Equal(s.Area, c.AreaId is { } a ? Areas.Single(x => x.Id == a).Name : null);
        Assert.Equal(s.Labels, c.LabelIds is { } l ? string.Join(',', l.Select(id => Labels.Single(x => x.Id == id).Name)) : null);
        Assert.Equal(s.Person, c.PersonId is { } p ? People.Single(x => x.Id == p).Name : null);
        Assert.Equal(s.Prio, c.Priority);
    }
}
