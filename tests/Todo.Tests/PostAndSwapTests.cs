using System.Net;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>The line after a capture (pure), and the base's post and swap on Today and All: the tick forms name the parts, the pages carry them, the sheet stands outside them; the tick post works without script: it redirects to the row's place, as it always did (PAGE-01).</summary>
public class PostAndSwapTests
{
    /// <summary>Whether the first <paramref name="marker"/> stands inside an element that carries <c>data-swap</c> (a rough count of open and close tags of divs, asides and paragraphs is not needed: the parts here are the last of their line, so it is enough that the sheet comes after none that is still open).</summary>
    private static bool InsidePart(string html, string marker)
    {
        var at = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at > 0, marker + " is on the page");
        var depth = new Stack<bool>();
        foreach (var m in System.Text.RegularExpressions.Regex.Matches(html[..at], @"<(/?)(div|aside|p|section)\b([^>]*)>"))
        {
            var g = ((System.Text.RegularExpressions.Match)m).Groups;
            if (g[1].Value == "/") { if (depth.Count > 0) depth.Pop(); }
            else depth.Push(g[3].Value.Contains("data-swap=", StringComparison.Ordinal));
        }
        return depth.Contains(true);
    }

    [Fact]
    public void The_capture_line_names_the_title_the_day_the_time_and_the_area_that_exist()
    {
        Assert.Equal("Take out the bins · Sat 12 Dec, 18:00 · Kitchen", CaptureHint.What("Take out the bins", "Sat 12 Dec", new TimeOnly(18, 0), "Kitchen"));
        Assert.Equal("Take out the bins · Sat 12 Dec", CaptureHint.What("Take out the bins", "Sat 12 Dec", null, null));
        Assert.Equal("Take out the bins · 07:05", CaptureHint.What("Take out the bins", null, new TimeOnly(7, 5), null));
        Assert.Equal("Take out the bins · Kitchen", CaptureHint.What("Take out the bins", null, null, "Kitchen"));
        Assert.Equal("Call", CaptureHint.What("Call", "", null, " "));
    }

    [Fact]
    public async Task A_tick_post_without_script_still_redirects_to_the_row_and_a_capture_leads_back_with_the_item()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var item = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Water the plants', current_date)", item, anna.Id);

        var tick = await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"));
        Assert.Equal(HttpStatusCode.SeeOther, tick.StatusCode);
        Assert.Equal($"/#item-{item}", tick.Headers.Location!.OriginalString);

        var capture = await kit.PostAsync("/capture", anna.Token, ("text", "Take out the bins tomorrow 18:00"), ("next", "/"));
        Assert.Equal(HttpStatusCode.SeeOther, capture.StatusCode);
        var to = capture.Headers.Location!.OriginalString;
        Assert.StartsWith("/?added=", to);
        var page = await kit.Client.SendAsync(kit.Get(to, anna.Token));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Take out the bins · ", html);
        // the tick forms say which parts they swap, and the parts are on the page (the names are the same on every load)
        Assert.Contains("<b-swap data-parts=\"today-groups today-side day-line up-days\">", html);
        foreach (var part in new[] { "today-groups", "today-side", "day-line" }) Assert.Contains($"data-swap=\"{part}\"", html);
        // the sheet is the base's and stands outside every swapped part
        Assert.Contains("<b-sheet", html);
        Assert.Contains("href=\"#quick-add\"", html);
        Assert.Contains("QuickAdd.js", html);
        Assert.False(InsidePart(html, "<b-sheet"), "the sheet must not sit inside a swapped part");
        var all = await (await kit.Client.SendAsync(kit.Get("/items", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("data-parts=\"items-sum items-list\"", all);
        Assert.Contains("data-swap=\"items-list\"", all);
        Assert.Contains("<b-table", all);
        Assert.False(InsidePart(all, "<b-sheet"), "the sheet must not sit inside a swapped part");
    }

    [Fact]
    public async Task A_done_row_keeps_its_area_in_the_meta_line_of_a_phone_in_the_page_that_a_tick_swaps_in()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var area = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        await kit.SqlAsync("insert into area (id, owner_id, name) values ($1, null, 'Garden')", area);
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on, area_id) values ($1, $2, 'Water the plants', current_date, $3)", item, anna.Id, area);
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", Guid.CreateVersion7().ToString()), ("next", "/"))).StatusCode);
        // the script swaps the groups of the page the post leads back to, so the row a tick makes is this one
        var html = await (await kit.Client.SendAsync(kit.Get("/", anna.Token))).Content.ReadAsStringAsync();
        var done = html[html.IndexOf("tick-title done", StringComparison.Ordinal)..];
        var sub = done[done.IndexOf("class=\"tick-sub\"", StringComparison.Ordinal)..];
        Assert.Contains("Garden", sub[..sub.IndexOf("</a>", StringComparison.Ordinal)]);
    }

    [Fact]
    public async Task The_undo_button_of_the_toast_posts_to_the_completion_with_the_session_and_only_for_the_own_completion()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var ben = await kit.AddPersonAsync("ben", "member");
        var item = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, 'Water the plants', current_date)", item, anna.Id);
        var cid = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", cid.ToString()), ("next", "/items"))).StatusCode);
        // the toast's button posts to this address with the page to lead back to (looked at in the browser); without the session's header the post is refused
        var bare = new HttpRequestMessage(HttpMethod.Post, $"/completions/{cid}/remove?next=%2Fitems") { Content = new FormUrlEncodedContent([]) };
        bare.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(TodoHost.AppIdValue), https: false) + "=" + anna.Token);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(bare)).StatusCode);
        // another person's completion is not found; the own one is taken back and leads to the page of the address
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/completions/{cid}/remove?next=%2Fitems", ben.Token)).StatusCode);
        var undo = await kit.PostAsync($"/completions/{cid}/remove?next=%2Fitems", anna.Token);
        Assert.Equal(HttpStatusCode.SeeOther, undo.StatusCode);
        Assert.StartsWith("/items#item-", undo.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_item_page_ticks_of_lines_steps_and_done_name_the_parts_and_the_parts_are_on_the_page()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var anna = await kit.AddPersonAsync("anna", "admin");
        var list = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        await kit.SqlAsync("insert into item (id, owner_id, title, holds) values ($1, $2, 'Weekly shop', 'checklist'), ($3, $2, 'Paint the shed', 'project')", list, anna.Id, project);
        await kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $2, $3, 'Milk', 1), ($4, $2, $3, 'Eggs', 2), ($5, $2, $6, 'Sand', 1), ($7, $2, $6, 'Prime', 2)",
            Guid.CreateVersion7(), anna.Id, list, Guid.CreateVersion7(), Guid.CreateVersion7(), project, Guid.CreateVersion7());
        var lines = await (await kit.Client.SendAsync(kit.Get($"/items/{list}", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("data-parts=\"item-progress item-bar item-lines\"", lines);
        foreach (var part in new[] { "item-progress", "item-bar", "item-lines" }) Assert.Contains($"data-swap=\"{part}\"", lines);
        Assert.True(InsidePart(lines, "Milk"), "the lines stand inside a swapped part");
        Assert.False(InsidePart(lines, "id=\"line-form\""), "the add form stays outside the swapped parts");
        Assert.Contains("LineForm.js", lines);          // an empty "New step" closes the menu it stands in
        var steps = await (await kit.Client.SendAsync(kit.Get($"/items/{project}", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("data-parts=\"item-state item-due item-progress item-bar item-lines item-months item-people item-history\"", steps);
        foreach (var part in new[] { "item-progress", "item-bar", "item-lines", "item-history" }) Assert.Contains($"data-swap=\"{part}\"", steps);
        Assert.True(InsidePart(steps, "Prime"), "the steps stand inside a swapped part");
        // the page's own Done (a project's next step) is a swapping form inside the bar's part
        Assert.Contains("<b-swap", steps[steps.IndexOf("data-swap=\"item-bar\"", StringComparison.Ordinal)..]);
    }
}
