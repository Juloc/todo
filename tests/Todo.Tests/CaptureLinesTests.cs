using System.Net;

namespace Todo.Tests;

/// <summary>Several lines in the quick-add sheet (docs/PLAN-best-in-class.md, wave 1.2) against a real PostgreSQL: the preview is a page step that saves nothing, "add" saves every line in one transaction, and one line that cannot be made saves none.</summary>
public class CaptureLinesTests
{
    private static async Task<(AppKit Kit, (Guid Id, string Token) Anna, (Guid Id, string Token) Ben)> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        return (kit, await kit.AddPersonAsync("anna", "admin"), await kit.AddPersonAsync("ben", "member"));
    }

    private static async Task<long> CountAsync(AppKit kit, string sql, params object?[] args) => (long)(await kit.SqlAsync(sql, args))!;

    [Fact]
    public async Task Several_lines_show_a_preview_that_saves_nothing_and_then_all_lines_are_saved_in_one_go()
    {
        var (k, anna, _) = await StartAsync();
        await using var _k = k;
        var text = "Buy milk tomorrow\nWash windows 30min\n\n  \nCall mum 6pm";
        var preview = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var html = await preview.Content.ReadAsStringAsync();
        Assert.Contains("Buy milk", html);
        Assert.Contains("Wash windows", html);
        Assert.Contains("Call mum", html);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item"));

        // the cross of the second row drops that line and shows the preview again, nothing saved
        var dropped = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"), ("drop", "2"));
        Assert.Equal(HttpStatusCode.OK, dropped.StatusCode);
        var droppedHtml = await dropped.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Wash windows", droppedHtml);
        Assert.Contains("Call mum", droppedHtml);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item"));

        var added = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"), ("do", "add"));
        Assert.Equal(HttpStatusCode.SeeOther, added.StatusCode);
        Assert.Equal(3L, await CountAsync(k, "select count(*) from item"));
        Assert.Equal((short)30, await k.SqlAsync("select minutes from item where title = 'Wash windows'"));
        Assert.NotNull(await k.SqlAsync("select due_time from item where title = 'Call mum'"));
    }

    [Fact]
    public async Task One_line_still_saves_at_once()
    {
        var (k, anna, _) = await StartAsync();
        await using var _k = k;
        var one = await k.PostAsync("/capture", anna.Token, ("text", "Pay rent 2h\n"), ("next", "/"));
        Assert.Equal(HttpStatusCode.SeeOther, one.StatusCode);
        Assert.Contains("added=", one.Headers.Location!.OriginalString);
        Assert.Equal((short)120, await k.SqlAsync("select minutes from item where title = 'Pay rent'"));
    }

    [Fact]
    public async Task A_line_that_cannot_be_made_saves_none_and_the_preview_marks_its_row()
    {
        var (k, anna, _) = await StartAsync();
        await using var _k = k;
        var text = "Fine one\nSecond fine\n" + new string('x', 250);          // a title of over 200 characters is refused by the item check
        var preview = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Matches("200 (Zeichen|characters)", await preview.Content.ReadAsStringAsync());
        var added = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"), ("do", "add"));
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Matches("200 (Zeichen|characters)", await added.Content.ReadAsStringAsync());
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item"));          // all or nothing
        // without the bad line the same text saves both
        var good = await k.PostAsync("/capture", anna.Token, ("text", "Fine one\nSecond fine"), ("next", "/"), ("do", "add"));
        Assert.Equal(HttpStatusCode.SeeOther, good.StatusCode);
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item"));
    }

    [Fact]
    public async Task More_than_twenty_lines_are_refused_and_nothing_is_saved()
    {
        var (k, anna, _) = await StartAsync();
        await using var _k = k;
        var text = string.Join('\n', Enumerable.Range(1, 21).Select(i => "Task " + i));
        var answer = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"), ("do", "add"));
        Assert.NotEqual(HttpStatusCode.SeeOther, answer.StatusCode);
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item"));
    }

    [Fact]
    public async Task A_private_area_of_another_person_named_with_a_hash_in_several_lines_is_not_used_and_not_shown()
    {
        var (k, anna, ben) = await StartAsync();
        await using var _k = k;
        var secret = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Geheimraum')", secret, ben.Id);
        var text = "Plan the week #geheimraum\nOther thing";
        var preview = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"));
        Assert.DoesNotContain("Geheimraum", await preview.Content.ReadAsStringAsync());
        var added = await k.PostAsync("/capture", anna.Token, ("text", text), ("next", "/"), ("do", "add"));
        Assert.Equal(HttpStatusCode.SeeOther, added.StatusCode);
        Assert.Equal("Plan the week #geheimraum", await k.SqlAsync("select title from item where title like 'Plan the week%'"));
        Assert.Equal(0L, await CountAsync(k, "select count(*) from item where area_id = $1", secret));
    }

    [Fact]
    public async Task Every_line_gets_the_column_of_the_plus_and_the_preview_keeps_it()
    {
        var (k, anna, ben) = await StartAsync();
        await using var _k = k;
        var home = Guid.CreateVersion7();
        var own = Guid.CreateVersion7();
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", home);
        await k.SqlAsync("insert into area (id, owner_id, name) values ($1, $2, 'Own')", own, anna.Id);

        // Haushalt: the preview carries the column in hidden fields, and the save makes household items given to nobody, a private area staying in the title
        var preview = await k.PostAsync("/capture", anna.Token, ("text", "Ours one\nOurs two #Own"), ("household", "1"), ("colday", "2026-12-30"), ("next", "/"));
        var html = await preview.Content.ReadAsStringAsync();
        Assert.Matches("name=\"household\"[^>]*value=\"1\"", html);
        Assert.Matches("name=\"colday\"[^>]*value=\"2026-12-30\"", html);
        await k.PostAsync("/capture", anna.Token, ("text", "Ours one\nOurs two #Own"), ("household", "1"), ("colday", "2026-12-30"), ("next", "/"), ("do", "add"));
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item where title in ('Ours one', 'Ours two #Own') and owner_id is null and assignee_id is null and area_id is null and due_on = '2026-12-30'"));

        // another person's column gives every line to them; the writer's own stays private; the words of a line win
        await k.PostAsync("/capture", anna.Token, ("text", "His one\nHis two #Own"), ("person", ben.Id.ToString()), ("next", "/"), ("do", "add"));
        Assert.Equal(2L, await CountAsync(k, "select count(*) from item where title in ('His one', 'His two #Own') and owner_id is null and assignee_id = $1 and area_id is null", ben.Id));
        await k.PostAsync("/capture", anna.Token, ("text", "Mine one\nMine two +ben"), ("person", anna.Id.ToString()), ("next", "/"), ("do", "add"));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where title = 'Mine one' and owner_id = $1 and assignee_id is null", anna.Id));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where title = 'Mine two' and assignee_id = $1", ben.Id));

        // an area's column and its day
        await k.PostAsync("/capture", anna.Token, ("text", "Rake\nMow 2026-12-31"), ("area", home.ToString()), ("colday", "2026-12-30"), ("next", "/"), ("do", "add"));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where title = 'Rake' and area_id = $1 and due_on = '2026-12-30'", home));
        Assert.Equal(1L, await CountAsync(k, "select count(*) from item where title = 'Mow' and area_id = $1 and due_on = '2026-12-31'", home));
    }
}
