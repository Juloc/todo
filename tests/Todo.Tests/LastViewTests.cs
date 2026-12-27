using System.Net;
using Xunit;

namespace Todo.Tests;

/// <summary>To-Do opens where the person was last: per person, a computer and a phone apart, and only when the app is opened, never on a way inside it.</summary>
public sealed class LastViewTests
{
    [Fact]
    public async Task Opening_the_app_leads_to_the_last_view_of_this_person_and_this_kind_of_device()
    {
        await using var kit = await AppKit.StartAsync();
        var (_, anna) = await kit.AddPersonAsync("anna", "member");
        var (_, ben) = await kit.AddPersonAsync("ben", "member");

        async Task<string?> Get(string path, string token, bool phone, string site)
        {
            var request = kit.Get(path, token);
            request.Headers.Add("Sec-Fetch-Site", site);
            request.Headers.Add("Sec-Fetch-Dest", "document");
            if (phone) request.Headers.Add("Sec-CH-UA-Mobile", "?1");
            var response = await kit.Client.SendAsync(request);
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.SeeOther);
            return response.Headers.Location?.OriginalString;
        }

        await Get("/areas?t=none", anna, false, "same-origin");
        await Get("/persons", anna, true, "same-origin");
        Assert.Equal("/areas?t=none", await Get("/", anna, false, "none"));
        Assert.StartsWith("/persons?t=", await Get("/", anna, true, "cross-site"));
        Assert.Null(await Get("/", ben, false, "none"));

        // "Liste" inside the app stays, and is then where it opens
        Assert.Null(await Get("/", anna, false, "same-origin"));
        Assert.Null(await Get("/", anna, false, "none"));
        Assert.StartsWith("/persons?t=", await Get("/", anna, true, "none"));
    }
}
