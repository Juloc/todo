using System.Net;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>The line after a capture (pure), and the tick post that works without script: it redirects to the row's place, as it always did (PAGE-01).</summary>
public class TickInPlaceTests
{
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
        Assert.Contains("TickInPlace.js", html);
        // the parts the script swaps are on the pages it runs on
        foreach (var part in new[] { "today-groups", "today-side", "day-line" }) Assert.Contains(part, html);
        var all = await (await kit.Client.SendAsync(kit.Get("/items", anna.Token))).Content.ReadAsStringAsync();
        Assert.Contains("TickInPlace.js", all);
        Assert.Contains("<b-table", all);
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
}
