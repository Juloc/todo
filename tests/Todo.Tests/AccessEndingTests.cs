
namespace Todo.Tests;

/// <summary>A person whose access ends (C-32) is read by no app and synced with no Google until they are let in again. Every value is made up.</summary>
public class AccessEndingTests
{
    [Fact]
    public async Task No_Google_list_is_synced_while_the_access_does_not_hold()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Anna, "acc-anna", "Mine")).Ok);
        await w.Kit.SqlAsync("update google_sync set next_sync_at = now() - interval '1 hour' where user_id = $1", w.Anna.Id);
        Assert.Contains(w.Anna.Id, await w.Store.DuePeopleAsync(10));

        await w.Kit.SqlAsync("update users set hub_ended_at = now() where id = $1", w.Anna.Id);

        Assert.Empty(await w.Store.DuePeopleAsync(10));
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_accounts where user_id = $1", w.Anna.Id));          // the connection stays the person's
    }

    [Fact]
    public async Task The_calendar_door_tells_nothing_of_a_person_whose_access_does_not_hold()
    {
        await using var w = await CalendarDoorTests.StartAsync();
        var client = w.Kit.Client;
        async Task<string> Plannable()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/plannable");
            request.Headers.Authorization = new("Bearer", w.Key);
            return await (await client.SendAsync(request)).Content.ReadAsStringAsync();
        }
        Assert.Contains("sub-anna", await Plannable());

        await w.Kit.SqlAsync("update users set hub_ended_at = now() where id = $1", w.Anna.Id);

        var after = await Plannable();
        Assert.DoesNotContain("sub-anna", after);
        Assert.Contains("sub-ben", after);
    }
}
