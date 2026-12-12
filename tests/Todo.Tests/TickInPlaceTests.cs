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

        Assert.Equal(HttpStatusCode.SeeOther, (await kit.PostAsync($"/items/{item}/done", anna.Token, ("cid", cid.ToString()), ("next", "/items"))).StatusCode);
        // (the hint of the tick carries the undo as a post to this address; looked at in the browser) without the session's header the post is refused; another person's completion is not found; the own one is taken back and leads to the address' page
        var bare = new HttpRequestMessage(HttpMethod.Post, $"/completions/{cid}/remove?next=%2Fitems") { Content = new FormUrlEncodedContent([]) };
        bare.Headers.Add("Cookie", Base.Ui.Cookies.SessionName(new Base.Ui.AppId(Todo.TodoHost.AppIdValue), https: false) + "=" + anna.Token);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await kit.Client.SendAsync(bare)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.PostAsync($"/completions/{cid}/remove?next=%2Fitems", ben.Token)).StatusCode);
        var undo = await kit.PostAsync($"/completions/{cid}/remove?next=%2Fitems", anna.Token);
        Assert.Equal(HttpStatusCode.SeeOther, undo.StatusCode);
        Assert.StartsWith("/items#item-", undo.Headers.Location!.OriginalString);
    }
}
