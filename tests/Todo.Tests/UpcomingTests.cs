using System.Net;
using Todo.Data;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>Demnächst and Eingang (docs/PLAN-daily-use.md, slice C): the day groups of the 14 days, the window, the inbox rule; and, against PostgreSQL, that the inbox never shows another person's private item.</summary>
public class UpcomingTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Today = D("2026-12-11");        // a Friday

    private static ItemRow Chore(string title, Rule rule, string starts, string? lastDone = null, string? lastDue = null) =>
        new(Guid.NewGuid(), title, true, null, null, rule, D(starts), null, null, "open", false, 1, lastDone is null ? null : D(lastDone), lastDue is null ? null : D(lastDue));

    private static ItemRow Task(string title, string? due, string? area = null, bool paused = false) =>
        new(Guid.NewGuid(), title, true, area, null, null, null, due is null ? null : D(due), null, "open", paused, 1, null, null);

    private static string[] Titles(UpcomingView v, string day) => [.. v.Days.Single(d => d.Day == D(day)).Rows.Select(r => r.Item.Title)];

    [Fact]
    public void A_late_weekly_chore_shows_once_on_its_next_day_and_not_again_today_as_late()
    {
        // weekly on Fridays, last due 6 days ago (a Saturday... the rule's days: Friday only), so it is late today; Today (the page) has the late row
        var stairs = Chore("Vacuum the stairs", new Rule("every", 1, "week", 0), "2026-11-27", lastDone: "2026-11-27", lastDue: "2026-11-27");
        var view = UpcomingPlan.Plan([stairs], Today, Today, false);
        Assert.DoesNotContain("Vacuum the stairs", Titles(view, "2026-12-11"));      // not again today as late
        Assert.Equal(["Vacuum the stairs"], Titles(view, "2026-12-18"));            // once, on its next day
        Assert.All(view.Days.SelectMany(d => d.Rows), r => Assert.Equal(0, r.LateDays));
        Assert.Equal(1, view.TodayOpen);            // it still counts for today (Today shows it late)
    }

    [Fact]
    public void A_daily_chore_reaches_every_day_of_a_window_far_ahead()
    {
        var daily = Chore("Feed the cat", new Rule("every", 1, "day", 0), "2026-12-11");
        var third = UpcomingPlan.Plan([daily], Today, Today.AddDays(28), false);        // the third page of "more days"
        Assert.All(third.Days, d => Assert.Equal(["Feed the cat"], Titles(third, d.Day.ToString("yyyy-MM-dd"))));
        Assert.Equal(["2027-01-08", "2027-01-21"], [third.Days[0].Day.ToString("yyyy-MM-dd"), third.Days[13].Day.ToString("yyyy-MM-dd")]);
        var far = UpcomingPlan.Plan([daily], Today, Today.AddDays(366), false);          // the furthest start
        Assert.All(far.Days, d => Assert.Single(d.Rows));
        Assert.Equal(Enumerable.Range(60, 3).Select(n => Today.AddDays(n)), TodayPlan.DueDays(daily, Today, Today.AddDays(60), Today.AddDays(62)));
        var every2 = Chore("Water", new Rule("every", 2, "day", 0), "2026-12-11");
        Assert.Equal([Today.AddDays(100), Today.AddDays(102)], TodayPlan.DueDays(every2, Today, Today.AddDays(99), Today.AddDays(103)));
    }

    [Fact]
    public void A_late_task_keeps_its_row_today()
    {
        var view = UpcomingPlan.Plan([Task("Pay the invoice", "2026-12-08")], Today, Today, false);
        Assert.Equal(["Pay the invoice"], Titles(view, "2026-12-11"));
    }

    [Fact]
    public void A_chores_next_occurrences_land_on_their_days_and_empty_days_stay_empty()
    {
        var plants = Chore("Water the plants", new Rule("every", 3, "day", 0), "2026-12-12");      // 12, 15, 18, 21, 24
        var tax = Task("Call the tax office", "2026-12-11");
        var photos = Task("Sort the photos", "2026-12-20");
        var view = UpcomingPlan.Plan([plants, tax, photos], Today, Today, false);
        Assert.Equal(14, view.Days.Length);
        Assert.Equal(Today, view.Days[0].Day);
        Assert.Equal(D("2026-12-24"), view.Days[13].Day);
        Assert.Equal(["Call the tax office"], Titles(view, "2026-12-11"));
        Assert.Equal(["Water the plants"], Titles(view, "2026-12-12"));
        Assert.Empty(Titles(view, "2026-12-13"));
        Assert.Equal(["Water the plants"], Titles(view, "2026-12-15"));
        Assert.Equal(["Sort the photos"], Titles(view, "2026-12-20"));
        Assert.Equal(["Water the plants"], Titles(view, "2026-12-24"));
    }

    [Fact]
    public void A_late_item_stands_on_today_only_and_an_item_without_a_day_nowhere()
    {
        var late = Task("Pay the invoice", "2026-12-08");
        var none = Task("Some time", null);
        var view = UpcomingPlan.Plan([late, none], Today, Today, false);
        Assert.Equal(["Pay the invoice"], Titles(view, "2026-12-11"));
        Assert.Equal(3, view.Days[0].Rows[0].LateDays);
        Assert.All(view.Days.Skip(1), d => Assert.Empty(d.Rows));
        Assert.Equal(1, view.TodayOpen);
        Assert.Equal(0, view.Ahead);
    }

    [Fact]
    public void The_window_moves_with_its_start_and_never_starts_in_the_past()
    {
        var photos = Task("Sort the photos", "2026-12-28");
        var later = UpcomingPlan.Plan([photos], Today, UpcomingPlan.Start(Today, D("2026-12-25")), false);
        Assert.Equal(D("2026-12-25"), later.Days[0].Day);
        Assert.Equal(["Sort the photos"], Titles(later, "2026-12-28"));
        Assert.Equal(Today, UpcomingPlan.Start(Today, D("2026-12-01")));
        Assert.Equal(Today, UpcomingPlan.Start(Today, null));
        Assert.Equal(Today, UpcomingPlan.Start(Today, D("2030-01-01")));
        // the strip is the week of the start (Mon 21 Dec to Sun 27 Dec) and the day shown is the start
        Assert.Equal(D("2026-12-21"), later.Strip[0].Day);
        Assert.True(later.Strip[4].IsShown);
    }

    [Fact]
    public void The_page_never_holds_more_rows_than_its_cap_and_says_so()
    {
        var chores = Enumerable.Range(0, 60).Select(n => Chore("Chore " + n, new Rule("every", 1, "day", 0), "2026-12-11")).ToArray();
        var view = UpcomingPlan.Plan(chores, Today, Today, false);
        Assert.Equal(UpcomingPlan.MaxPageRows, view.Days.Sum(d => d.Rows.Length));
        Assert.True(view.Capped);
        Assert.Equal(TodayPlan.MaxRows, view.Days[0].Rows.Length);
    }

    [Fact]
    public void Ahead_counts_the_seven_days_after_today()
    {
        var plants = Chore("Water the plants", new Rule("every", 3, "day", 0), "2026-12-12");      // 12, 15, 18: three in 12..18
        var today = Task("Today's", "2026-12-11");
        var edge = Task("On the eighth day", "2026-12-19");
        var inside = Task("On the seventh day", "2026-12-18");
        Assert.Equal(4, UpcomingPlan.Ahead([plants, today, edge, inside], Today));
    }

    [Fact]
    public void The_inbox_holds_only_open_items_without_a_day_a_rule_an_area_or_a_pause()
    {
        Assert.True(Inbox.Matches(Task("Call the plumber", null)));
        Assert.False(Inbox.Matches(Task("Has a day", "2026-12-12")));
        Assert.False(Inbox.Matches(Task("Has an area", null, area: "Kitchen")));
        Assert.False(Inbox.Matches(Task("Paused", null, paused: true)));
        Assert.False(Inbox.Matches(Chore("Comes back", new Rule("every", 3, "day", 0), "2026-12-12")));
        Assert.False(Inbox.Matches(Task("Done", null) with { State = "done" }));
    }

    [Fact]
    public async Task The_tab_without_area_lists_in_the_order_made_and_never_another_persons_private_item()
    {
        await using var kit = await AppKit.StartAsync();
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var area = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, null, 'Kitchen', 'home')", area);
        async Task Add(string title, Guid? owner, Guid? inArea, string? due, int minutesAgo) =>
            await kit.SqlAsync("insert into item (id, owner_id, area_id, title, due_on, created_at) values ($1, $2, $3, $4, $5::date, now() - $6 * interval '1 minute')", Guid.CreateVersion7(), owner, inArea, title, due, minutesAgo);
        await Add("Old household note", null, null, null, 30);
        await Add("New household note", null, null, null, 5);
        await Add("Annas private note", anna.Id, null, null, 10);
        await Add("Has an area", null, area, null, 1);
        await Add("Has a day", null, null, "2026-12-30", 1);

        var ben_ = await (await kit.Client.SendAsync(kit.Get("/areas?t=none", ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains("New household note", ben_);
        Assert.Contains("Old household note", ben_);
        Assert.DoesNotContain("Annas private note", ben_);
        Assert.DoesNotContain("Has an area", ben_);
        Assert.Contains("Has a day", ben_);
        Assert.True(ben_.IndexOf("Old household note", StringComparison.Ordinal) < ben_.IndexOf("New household note", StringComparison.Ordinal));

        var annas = await (await kit.Client.SendAsync(kit.Get("/areas?t=none", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("Annas private note", annas);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get("/", ben.Token))).StatusCode);
    }

    [Fact]
    public async Task A_later_day_in_the_list_never_says_today()
    {
        await using var kit = await AppKit.StartAsync();
        var ben = await kit.AddPersonAsync("ben", "member");
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on, due_time) values ($1, $2, 'Later with a time', current_date + 3, time '17:00')", Guid.CreateVersion7(), ben.Id);
        var page = await (await kit.Client.SendAsync(kit.Get("/", ben.Token))).Content.ReadAsStringAsync();
        Assert.Contains("Later with a time", page);
        Assert.Contains("17:00", page);
        var later = page[page.LastIndexOf("<section", page.IndexOf("Later with a time", StringComparison.Ordinal), StringComparison.Ordinal)..];
        Assert.DoesNotContain(">heute<", later);
        Assert.DoesNotContain(">today<", later);
    }
}
