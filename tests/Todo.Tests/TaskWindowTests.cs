using System.Net;

namespace Todo.Tests;

/// <summary>The task window through its page: the acts, the words that save themselves, the steps, the facts.</summary>
public class TaskWindowTests
{
    private static async Task<string> PageAsync(AppKit kit, string path, string token)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<Guid> ItemAsync(AppKit kit, Guid? owner, string title, int? due = 0)
    {
        var id = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, current_date + $4::int)", id, owner, title, due);
        return id;
    }

    private static async Task<AppKit> StartAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        kit.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        return kit;
    }

    [Fact]
    public async Task The_window_has_its_keys_above_its_words_as_fields_and_the_full_form_as_a_fact()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, null, "Water the plants", due: -3);
        var html = await PageAsync(kit, $"/items/{id}/window?from=%2Fitems", token);
        Assert.Contains("like-sheet", html);
        Assert.Contains("form=\"win-done\"", html);
        Assert.Contains("form=\"win-delete\"", html);
        Assert.Contains("class=\"ts-title\"", html);
        Assert.Contains("class=\"ts-note\"", html);
        Assert.Contains("Add a step", html);
        Assert.Contains("late-text", html);
        Assert.Contains("All details", html);
        Assert.DoesNotContain("sheet-foot", html);
        Assert.DoesNotContain("days late", html);
        Assert.DoesNotContain($"href=\"/items/{id}?from=", html);
        Assert.Contains($"/items/{id}/edit?from=", html);
    }

    [Fact]
    public async Task Title_and_note_save_themselves_and_the_first_step_keeps_the_cursor()
    {
        await using var kit = await StartAsync();
        var (anna, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, anna, "Plain");
        var window = $"/items/{id}/window?from=%2Fitems";

        var saved = await kit.PostAsync(window, token, ("do", "title"), ("value", "Renamed"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal(window, saved.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync(window, token, ("do", "note"), ("value", "Two\r\nlines"))).StatusCode);
        Assert.Equal("Renamed|Two\nlines", await kit.SqlAsync("select title || '|' || replace(note, chr(13), '') from item where id = $1", id));
        var refused = await kit.PostAsync(window, token, ("do", "title"), ("value", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("notice", await refused.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync(window, ben, ("do", "title"), ("value", "Mine"))).StatusCode);

        var added = await kit.PostAsync(window, token, ("do", "add"), ("title", "First"));
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var html = await added.Content.ReadAsStringAsync();
        Assert.Contains("First", html);
        Assert.Contains("autofocus", html);
        Assert.Equal("checklist", await kit.SqlAsync("select holds from item where id = $1", id));
        Assert.DoesNotContain("autofocus", await PageAsync(kit, window, token));

        // the delete works after the changes above raised the version, and offers Undo
        var gone = await kit.PostAsync("/items/bulk", token, ("do", "delete"), ("id", id.ToString()), ("next", "/items"));
        Assert.Equal(HttpStatusCode.SeeOther, gone.StatusCode);
        Assert.Equal(1L, await kit.SqlAsync("select count(*) from item where id = $1 and deleted_at is not null", id));
    }

    [Fact]
    public async Task A_done_task_shows_plain_words_and_opens_again_and_a_reader_has_no_keys()
    {
        await using var kit = await AppKit.StartAsync(background: false, options: o => o with { Roles = [o.Roles[0], new("member", new Base.Core.Localized("Member", "Mitglied"), ["items.read"])] });
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var (_, reader) = await kit.AddPersonAsync("ben", "member");
        var id = await ItemAsync(kit, null, "Bins");
        var cid = Guid.CreateVersion7();
        await kit.PostAsync($"/items/{id}/done", token, ("cid", cid.ToString()), ("next", "/"));
        var done = await PageAsync(kit, $"/items/{id}/window", token);
        Assert.Contains($"/completions/{cid}/remove", done);
        Assert.DoesNotContain("class=\"ts-title\"", done);
        var read = await PageAsync(kit, $"/items/{id}/window", reader);
        foreach (var no in new[] { "form=\"win-done\"", "form=\"win-delete\"", "class=\"ts-title\"", "ts-new", "&amp;pick=", "/edit?from=" }) Assert.DoesNotContain(no, read);
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.PostAsync($"/items/{id}/window", reader, ("do", "title"), ("value", "x"))).StatusCode);
    }

    [Fact]
    public async Task The_full_form_opened_from_the_window_leads_back_to_it()
    {
        await using var kit = await StartAsync();
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        var id = await ItemAsync(kit, null, "Bins");
        var window = $"/items/{id}/window?from=%2Fitems";
        var edit = $"/items/{id}/edit?from={Uri.EscapeDataString(window)}";
        Assert.Contains($"href=\"{window}\"", await PageAsync(kit, edit, token));
        var saved = await kit.PostAsync(edit, token, ("title", "Bins out"), ("kind", "task"), ("version", "1"), ("who", "household"));
        Assert.Equal(window, saved.Headers.Location!.OriginalString);
    }
}
