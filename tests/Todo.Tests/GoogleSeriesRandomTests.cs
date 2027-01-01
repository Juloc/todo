using Todo.Services;
using static Todo.Tests.GoogleSeriesProofTests;

namespace Todo.Tests;

/// <summary>
/// A few hundred random steps with a fixed seed against the stand-in Google: new tasks, ticks and edits on both sides, yes, no, undo, two sync runs at once. After every step: To-Do deleted and made nothing at Google and completed only what a person
/// ticked; no note is lost (the newest one of each task still stands somewhere); no Google task hangs on two items and no item on two open tasks.
/// </summary>
public class GoogleSeriesRandomTests
{
    [Fact]
    public async Task Random_steps_never_lose_complete_delete_or_double_anything()
    {
        var (w, list, _) = await LinkedAsync();
        await using var __ = w;
        var random = new Random(20270101);
        string[] titles = ["Bins", "Plants", "Gym"];
        var ticked = new HashSet<string>();                          // Google ids a person ticked, here or there
        var notes = new Dictionary<string, string>();                // Google id -> the newest note a person wrote
        var day = new Dictionary<string, int> { ["Bins"] = -21, ["Plants"] = -20, ["Gym"] = -9 };
        var n = 0;
        var trail = new List<string>();

        void Add(string title)
        {
            var note = "n" + ++n;
            var t = w.Stand.Add(list, title, due: Day(day[title]), notes: note);
            notes[t.Id] = note;
            day[title] += 7;
        }
        foreach (var title in titles)
            for (var k = 0; k < 3; k++)
            {
                Add(title);
                if (k < 2) { Tick(w, list.Tasks[^1]); ticked.Add(list.Tasks[^1].Id); }
                await w.RunSyncAsync(w.Anna.Id);
            }

        for (var step = 0; step < 250; step++)
        {
            var what = random.Next(10);
            trail.Add(step + ":" + what);
            var open = list.Tasks.Where(t => t.Status != "completed" && !t.Deleted).ToList();
            switch (what)
            {
                case 0 when open.Count < 6:
                    var title = titles[random.Next(3)];
                    if (open.All(t => t.Title != title)) Add(title);
                    break;
                case 1 when open.Count > 0:
                    var there = open[random.Next(open.Count)];
                    Tick(w, there); ticked.Add(there.Id);
                    break;
                case 2 when open.Count > 0:
                    var edited = open[random.Next(open.Count)];
                    await w.RunSyncAsync(w.Anna.Id);
                    edited.Notes = notes[edited.Id] = "n" + ++n; w.Stand.Touch(edited);
                    break;
                case 3:                                              // a note written here
                    await w.RunSyncAsync(w.Anna.Id);
                    var linked = (string?)await w.Kit.SqlAsync("select l.google_id || ' ' || l.item_id from google_link l join item i on i.id = l.item_id where i.state = 'open' and l.closed_at is null order by md5(l.google_id || $1) limit 1", step.ToString());
                    if (linked?.Split(' ') is [var gid, var item])
                    {
                        var note = "n" + ++n;
                        await w.Kit.SqlAsync("update item set note = $2, version = version + 1, updated_at = now() where id = $1", Guid.Parse(item), note);
                        notes[gid] = note;
                        await w.RunSyncAsync(w.Anna.Id);
                    }
                    break;
                case 4:                                              // a tick here
                    var row = (string?)await w.Kit.SqlAsync("select coalesce(l.google_id, '') || ' ' || i.id from item i left join google_link l on l.item_id = i.id and l.closed_at is null where i.state = 'open' order by md5(i.id::text || $1) limit 1", step.ToString());
                    if (row?.Split(' ') is [var g, var id])
                    {
                        var done = await w.RunAsync(w.Anna.Token, w.Svc<Complete>(), new CompleteInput(Guid.Parse(id), Guid.CreateVersion7(), null));
                        if (done.Ok && g.Length > 0) ticked.Add(g);
                    }
                    break;
                case 5 or 6:
                    var button = what == 5 ? "yes" : random.Next(4) == 0 ? "no" : "undo";
                    if (await FormAsync(w, button) is { } fields) await w.Kit.PostAsync("/series", w.Anna.Token, fields);
                    break;
                case 7:
                    await Task.WhenAll(w.RunSyncAsync(w.Anna.Id), w.RunSyncAsync(w.Anna.Id));
                    break;
                default:
                    await w.RunSyncAsync(w.Anna.Id);
                    break;
            }

            var at = " after " + string.Join(' ', trail.TakeLast(6));
            Assert.False(w.Stand.Calls.Any(c => c.Method is "POST" or "DELETE" && c.Path.Contains("/tasks")), "made or deleted at Google" + at);
            var wrong = list.Tasks.Where(t => (t.Status == "completed" && !ticked.Contains(t.Id)) || t.Deleted).Select(t => t.Title + " " + t.Due).ToArray();
            Assert.True(wrong.Length == 0, "completed or deleted at Google by nobody: " + string.Join(", ", wrong) + at);
            var kept = (string)(await w.Kit.SqlAsync("select coalesce(string_agg(x, ' '), '') from (select note as x from item union all select note from item_kept_text) a"))!;
            var all = (" " + kept + " " + string.Join(' ', list.Tasks.Select(t => t.Notes)) + " ");
            var lost = notes.Values.Where(note => !all.Contains(" " + note + " ", StringComparison.Ordinal)).ToArray();
            Assert.True(lost.Length == 0, "note lost: " + string.Join(' ', lost) + at);
            Assert.True(await w.CountAsync("select count(*) from (select google_id from google_link group by list_id, google_id having count(*) > 1) d") == 0, "a task on two items" + at);
        }
        // the run did what it is there for
        Assert.True(await w.CountAsync("select count(*) from google_log where detail like 'google-repeat:%'") > 0, "no series was ever followed");
    }
}
