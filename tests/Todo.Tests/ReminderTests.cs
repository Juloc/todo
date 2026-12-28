using Base.Ui;
using Microsoft.Extensions.DependencyInjection;
using Todo.Data;
using Todo.Logic;
using Todo.Reminders;
using Todo.Services;

namespace Todo.Tests;

/// <summary>Who is reminded of what and when (docs/ARCHITECTURE.md, section 10): the pure rule, and against a real PostgreSQL that a message is queued once per item, occurrence and person, whatever happens to the process.</summary>
public class ReminderTests
{
    private static readonly Guid Anna = Guid.Parse("00000000-0000-7000-8000-0000000000b1"), Ben = Guid.Parse("00000000-0000-7000-8000-0000000000b2");
    private static readonly DateOnly Today = new(2026, 12, 8);

    private static ItemRow Item(string title, DateOnly? due, bool rotates = false, DateOnly? lastDone = null, Guid? assignee = null) =>
        new(Guid.NewGuid(), title, true, null, null, rotates ? new Rule("every", 7, "day", 0) : null, rotates ? Today.AddDays(-7) : null, rotates ? null : due, null, "open", false, 1, lastDone, lastDone, assignee, null, rotates);

    private static IReadOnlyList<ReminderPick> Pick(IReadOnlyList<ItemRow> items, Guid me, bool timeHasCome, ISet<Guid>? silent = null, ISet<Guid>? turned = null, RotationBook? book = null, int minute = 0)
    {
        book ??= RotationBook.Empty;
        var view = TodayPlan.Plan(items, [], Today, Today, false, me, book);
        return ReminderRules.Pick(items, view, book, me, Today, minute, timeHasCome, silent ?? new HashSet<Guid>(), turned ?? new HashSet<Guid>());
    }

    [Fact]
    public void An_item_due_today_is_picked_from_the_reminder_time_on_and_not_before()
    {
        var items = new[] { Item("Water the plants", Today) };
        Assert.Empty(Pick(items, Anna, timeHasCome: false));
        var p = Assert.Single(Pick(items, Anna, timeHasCome: true));
        Assert.Equal((ReminderRules.Due, Today), (p.Kind, p.Occurrence));
    }

    [Fact]
    public void An_item_with_a_time_of_its_own_is_picked_at_that_minute_and_shortly_after_whatever_the_reminder_time_is()
    {
        var call = Item("Call", Today) with { Time = new TimeOnly(14, 3) };
        var items = new[] { call, Item("No time", Today), Item("Tomorrow", Today.AddDays(1)) with { Time = new TimeOnly(14, 3) } };
        Assert.Empty(Pick(items, Anna, false, minute: 14 * 60 + 2));
        var p = Assert.Single(Pick(items, Anna, false, minute: 14 * 60 + 3));
        Assert.Equal((call.Id, ReminderRules.Time, Today, 14 * 60 + 3), (p.Item.Id, p.Kind, p.Occurrence, p.Minute));
        Assert.Single(Pick(items, Anna, false, minute: 14 * 60 + 17));
        Assert.Empty(Pick(items, Anna, false, minute: 14 * 60 + 18));                          // typed in for a time long gone: nothing
        Assert.Empty(Pick(items, Anna, false, silent: new HashSet<Guid> { call.Id }, minute: 14 * 60 + 3));
    }

    [Fact]
    public void A_late_item_a_later_item_one_for_another_person_and_one_that_wants_no_reminder_are_not_picked()
    {
        var late = Item("Late", Today.AddDays(-2));
        var later = Item("Later", Today.AddDays(1));
        var others = Item("Ben's", Today, assignee: Ben);
        var mine = Item("Mine", Today, assignee: Anna);
        var silent = Item("Silent", Today);
        var picks = Pick([late, later, others, mine, silent], Anna, true, silent: new HashSet<Guid> { silent.Id });
        Assert.Equal([mine.Id], picks.Select(p => p.Item.Id));
    }

    [Fact]
    public void A_rotating_chore_that_somebody_else_just_ticked_is_a_turn_for_the_next_person_once_per_tick_and_needs_no_reminder_time()
    {
        var chore = Item("Vacuum", null, rotates: true, lastDone: Today.AddDays(-1));
        var book = new RotationBook(new Dictionary<Guid, List<Seat>> { [chore.Id] = [new Seat(Anna, "anna", 0, 3), new Seat(Ben, "ben", 1, 2)] }, []);     // Ben did it the fewest times: his turn
        var turned = new HashSet<Guid> { chore.Id };
        var p = Assert.Single(Pick([chore], Ben, timeHasCome: false, turned: turned, book: book));
        Assert.Equal((ReminderRules.Turn, Today.AddDays(-1)), (p.Kind, p.Occurrence));
        Assert.Empty(Pick([chore], Anna, false, turned: turned, book: book));                 // not Anna's turn
        Assert.Empty(Pick([chore], Ben, false, book: book));                                  // nobody else ticked it lately
        Assert.Empty(Pick([chore], Ben, false, silent: new HashSet<Guid> { chore.Id }, turned: turned, book: book));
    }

    [Fact]
    public void The_minute_of_the_day_is_read_in_the_zone_and_a_choice_is_written_as_hours_and_minutes()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        Assert.Equal((new DateOnly(2026, 12, 9), 30), ReminderRules.Local(new DateTimeOffset(2026, 12, 8, 23, 30, 0, TimeSpan.Zero), berlin));
        Assert.Equal(450, ReminderInput.Minute("07:30"));
        Assert.Null(ReminderInput.Minute("24:00"));
        Assert.Null(ReminderInput.Minute("7:30"));
        Assert.Equal("07:30", new ReminderChoice(true, 450, true).AtText);
    }

    private static async Task<int> MessagesAsync(AppKit kit, string where = "true") => Convert.ToInt32(await kit.SqlAsync($"select count(*) from hub_messages where {where}"));

    [Fact]
    public async Task A_reminder_is_queued_once_whatever_the_number_of_rounds_and_restarts_and_the_persons_choice_is_kept()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");            // no hub sub: a local account gets nothing
        await kit.SqlAsync("update users set hub_sub = 'sub-anna' where id = $1", anna.Id);
        var due = Guid.NewGuid();
        await kit.SqlAsync("insert into item (id, title, due_on) values ($1, 'Water the plants', date '2026-12-08'), ($2, 'Quiet one', date '2026-12-08'), ($3, 'Tomorrow', date '2026-12-09')", due, Guid.NewGuid(), Guid.NewGuid());
        await kit.SqlAsync("update item set no_reminder = true where title = 'Quiet one'");
        var round = kit.App.Services.GetRequiredService<ReminderRound>();
        var early = new DateTimeOffset(2026, 12, 8, 6, 0, 0, TimeSpan.Zero);
        var late = new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);

        await round.RunAsync(early, TestContext.Current.CancellationToken);
        Assert.Equal(0, await MessagesAsync(kit));                                           // before 07:30
        await round.RunAsync(late, TestContext.Current.CancellationToken);
        await round.RunAsync(late.AddMinutes(1), TestContext.Current.CancellationToken);
        await kit.App.Services.GetRequiredService<ReminderRound>().RunAsync(late.AddHours(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, await MessagesAsync(kit));
        Assert.Equal("sub-anna", await kit.SqlAsync("select audience_person from hub_messages"));
        Assert.Equal("/items/" + due.ToString("D"), await kit.SqlAsync("select href from hub_messages"));
        Assert.Equal(1, Convert.ToInt32(await kit.SqlAsync("select count(*) from reminder_sent where user_id = $1 and kind = 'due'", anna.Id)));

        // the next day it is sent again (a new occurrence); a person who switched it off, or moved the time later, is not reminded
        await kit.SqlAsync("update item set due_on = date '2026-12-09' where id = $1", due);
        await kit.SqlAsync("insert into person_reminder (user_id, enabled, at_minute) values ($1, true, 600)", anna.Id);
        await round.RunAsync(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);
        Assert.Equal(1, await MessagesAsync(kit));                                           // 09:00 is before 10:00
        await round.RunAsync(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);
        Assert.Equal(2, await MessagesAsync(kit));                                           // Water the plants and Tomorrow, due on the 9th: one message for the day
        Assert.Equal("/", await kit.SqlAsync("select href from hub_messages order by id desc limit 1"));
        Assert.Equal(2, Convert.ToInt32(await kit.SqlAsync("select count(*) from reminder_sent where occurrence = date '2026-12-09'")));
        // ten more are put on this day after its message: none of them is one more
        await kit.SqlAsync("insert into item (id, title, due_on) select gen_random_uuid(), 'More ' || n, date '2026-12-09' from generate_series(1, 10) n");
        await round.RunAsync(new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);
        await round.RunAsync(new DateTimeOffset(2026, 12, 9, 16, 0, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);
        Assert.Equal(2, await MessagesAsync(kit));
        await kit.SqlAsync("update person_reminder set enabled = false where user_id = $1", anna.Id);
        await kit.SqlAsync("update item set due_on = date '2026-12-10' where due_on = date '2026-12-09'");
        await round.RunAsync(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);
        Assert.Equal(2, await MessagesAsync(kit));
        Assert.Equal(0, Convert.ToInt32(await kit.SqlAsync("select count(*) from reminder_sent where user_id = $1", ben.Id)));
    }

    [Fact]
    public async Task A_task_with_a_time_is_one_message_at_that_time_and_one_more_when_it_is_moved_to_a_later_time()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        await kit.SqlAsync("update users set hub_sub = 'sub-anna' where id = $1", anna.Id);
        await kit.SqlAsync("insert into person_reminder (user_id, enabled, at_minute) values ($1, true, 1380)", anna.Id);          // the overview of the day comes at 23:00: not in the way here
        var zone = kit.App.Services.GetRequiredService<Base.Service.Zones>().Default;
        DateTimeOffset At(int hour, int minute) { var t = new DateTime(2026, 12, 8, hour, minute, 0); return new DateTimeOffset(t, zone.GetUtcOffset(t)).ToUniversalTime(); }
        var id = Guid.NewGuid();
        await kit.SqlAsync("insert into item (id, title, due_on, due_time) values ($1, 'Call', date '2026-12-08', time '14:03')", id);
        var round = kit.App.Services.GetRequiredService<ReminderRound>();
        await round.RunAsync(At(14, 2), TestContext.Current.CancellationToken);
        Assert.Equal(0, await MessagesAsync(kit));
        await round.RunAsync(At(14, 3), TestContext.Current.CancellationToken);
        await round.RunAsync(At(14, 4), TestContext.Current.CancellationToken);
        Assert.Equal(1, await MessagesAsync(kit));
        Assert.Equal("/items/" + id.ToString("D"), await kit.SqlAsync("select href from hub_messages"));
        await kit.SqlAsync("update item set due_time = time '16:00' where id = $1", id);
        await round.RunAsync(At(16, 0), TestContext.Current.CancellationToken);
        await round.RunAsync(At(16, 1), TestContext.Current.CancellationToken);
        Assert.Equal(2, await MessagesAsync(kit));
    }

    [Fact]
    public async Task The_time_is_the_persons_own_not_the_servers()
    {
        await using var kit = await AppKit.StartAsync(background: false);          // the installation has no zone of its own: UTC
        var anna = await kit.AddPersonAsync("anna", "admin");
        await kit.SqlAsync("update users set hub_sub = 'sub-anna' where id = $1", anna.Id);
        await kit.SqlAsync("insert into person_reminder (user_id, enabled, at_minute) values ($1, true, 1380)", anna.Id);
        await kit.SqlAsync("insert into user_settings (user_id, key, value) values ($1, 'zone_device', '\"Europe/Berlin\"'::jsonb)", anna.Id);
        await kit.SqlAsync("insert into item (id, title, due_on, due_time) values (gen_random_uuid(), 'Call', date '2026-12-08', time '14:03')");
        var round = kit.App.Services.GetRequiredService<ReminderRound>();
        await round.RunAsync(new DateTimeOffset(2026, 12, 8, 13, 2, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);
        Assert.Equal(0, await MessagesAsync(kit));
        await round.RunAsync(new DateTimeOffset(2026, 12, 8, 13, 3, 0, TimeSpan.Zero), TestContext.Current.CancellationToken);          // 14:03 in Berlin
        Assert.Equal(1, await MessagesAsync(kit));
    }

    [Fact]
    public async Task The_choice_is_saved_for_the_person_only_and_a_wrong_time_is_refused()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var good = await kit.PostAsync("/settings/reminders", anna.Token, ("at", "06:15"));          // the switch is off when it is not posted
        Assert.Equal(System.Net.HttpStatusCode.SeeOther, good.StatusCode);
        Assert.Equal((false, (short)375), (await ReadAsync(kit, anna.Id)).Value);
        Assert.Null((await ReadAsync(kit, ben.Id)).Row);                                              // Ben's choice is untouched: no row, so the defaults
        var bad = await kit.PostAsync("/settings/reminders", anna.Token, ("enabled", "1"), ("at", "25:99"));
        Assert.NotEqual(System.Net.HttpStatusCode.SeeOther, bad.StatusCode);
        Assert.Equal((false, (short)375), (await ReadAsync(kit, anna.Id)).Value);
    }

    private static async Task<((bool, short) Value, object? Row)> ReadAsync(AppKit kit, Guid user)
    {
        var row = await kit.SqlAsync("select 1 from person_reminder where user_id = $1", user);
        if (row is null) return (default, null);
        return (((bool)(await kit.SqlAsync("select enabled from person_reminder where user_id = $1", user))!, (short)(await kit.SqlAsync("select at_minute from person_reminder where user_id = $1", user))!), row);
    }

    [Theory]
    [InlineData("08:59:00", 61)]
    [InlineData("08:59:59.500", 1.5)]
    [InlineData("09:00:01", 60)]
    public void The_next_round_is_one_second_after_the_next_full_minute(string now, double seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), ReminderWorker.Wait(DateTimeOffset.Parse("2026-12-28T" + now + "Z", System.Globalization.CultureInfo.InvariantCulture)));
}
