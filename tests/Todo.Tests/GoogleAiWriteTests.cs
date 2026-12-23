using System.Net;
using System.Reflection;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Ai;
using Todo.Google;
using Todo.Services;

namespace Todo.Tests;

/// <summary>
/// The switch per linked Google list "the AI may write here" (docs/GOOGLE-SYNC.md, section 10): while it is off no tool adds or changes an item of the list, whatever the switch says no ordinary tool deletes a task at Google, both refuse the whole call and
/// name the tool that asks, and a person on a page notices nothing. The tools run here as a caller of the tool door with a person's yes, so also the deleting ones get as far as their work.
/// </summary>
public class GoogleAiWriteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Anna with a linked list (its area, one item that is a task at Google and one that is not there yet), an area without a list and an item in it.</summary>
    private sealed record Home(AppKit Kit, (Guid Id, string Token) Anna, Guid List, Guid Linked, Guid Free, Guid Synced, Guid Fresh, Guid Loose) : IAsyncDisposable
    {
        public static async Task<Home> StartAsync(bool open)
        {
            var kit = await AppKit.StartAsync(background: false);
            var anna = await kit.AddPersonAsync("anna", "member");
            Guid list = Guid.CreateVersion7(), linked = Guid.CreateVersion7(), free = Guid.CreateVersion7(), synced = Guid.CreateVersion7(), fresh = Guid.CreateVersion7(), loose = Guid.CreateVersion7();
            await kit.SqlAsync("insert into area (id, owner_id, name, icon) values ($1, $3, 'Errands', 'list'), ($2, $3, 'Garden', 'home')", linked, free, anna.Id);
            await kit.SqlAsync("insert into google_list (id, user_id, google_id, title, area_id, chosen, ai_write) values ($1, $2, 'g-list', 'Errands', $3, true, $4)", list, anna.Id, linked, open);
            await kit.SqlAsync("insert into item (id, owner_id, area_id, title, due_on) values ($1, $4, $5, 'Synced', current_date), ($2, $4, $5, 'Fresh', current_date), ($3, $4, $6, 'Loose', current_date)", synced, fresh, loose, anna.Id, linked, free);
            await kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) values ($1, $2, $3, 'g-task', 'h')", synced, anna.Id, list);
            await kit.SqlAsync("delete from google_outbox");
            return new(kit, anna, list, linked, free, synced, fresh, loose);
        }

        public ValueTask DisposeAsync() => Kit.DisposeAsync();

        /// <summary>The tool as the door runs it once the person has said yes: a caller that came with a token, one transaction, an error rolls back.</summary>
        public async Task<Result<TOut>> ToolAsync<TIn, TOut>(Service<TIn, TOut> service, TIn input)
        {
            var caller = (await CallerAsync()) with { Via = Via.Token };
            await using var tx = await SqlTx.BeginAsync(Kit.App.Services.GetRequiredService<DataSources>().Write, Ct);
            var run = typeof(Service<TIn, TOut>).GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var done = await (ValueTask<Result<TOut>>)run.Invoke(service, [new Call<TIn>(input, caller, tx, Ct)])!;
            if (done.Ok) await tx.CommitAsync(Ct); else await tx.RollbackAsync();
            return done;
        }

        /// <summary>The same service as a page runs it.</summary>
        public async Task<Result<TOut>> PageAsync<TIn, TOut>(Service<TIn, TOut> service, TIn input)
        {
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            await rs.ResolveCallerAsync(Anna.Token, Ct);
            return await rs.Run(service, input, Ct);
        }

        private async Task<Caller> CallerAsync()
        {
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            return (await rs.ResolveCallerAsync(Anna.Token, Ct))!;
        }

        public T Svc<T>() where T : class => Kit.App.Services.GetRequiredService<T>();

        /// <summary>Everything a refused call must leave as it was.</summary>
        public async Task<string> PrintAsync() => (string)(await Kit.SqlAsync("""
            select coalesce((select string_agg(i::text, ',' order by i.id) from item i), '') || coalesce((select string_agg(l::text, ',' order by l.item_id) from item_label l), '') || coalesce((select string_agg(o::text, ',' order by o.id) from google_outbox o), '')
                || coalesce((select string_agg(k::text, ',') from google_link k), '') || coalesce((select string_agg(c::text, ',' order by c.id) from completion c), '') || coalesce((select string_agg(e::text, ',' order by e.id) from ai_week_entry e), '')
            """))!;

        public Task<object?> DeletesAsync() => Kit.SqlAsync("select count(*) from google_outbox where op = 'delete'");

        /// <summary>The call is refused with the code, the message names the tool that asks, and nothing changed.</summary>
        public async Task RefusedAsync<TIn, TOut>(Service<TIn, TOut> service, TIn input, bool deletes, int items = 1)
        {
            var before = await PrintAsync();
            var r = await ToolAsync(service, input);
            var name = service.GetType().Name;
            Assert.False(r.Ok, name);
            Assert.True(r.Error!.Code == (deletes ? "google.ai_delete" : "google.ai_closed"), name + ": " + r.Error.Code);
            Assert.Contains(deletes ? "take_out_of_google" : "write_google_item", r.Error.Message);
            Assert.Contains(items == 1 ? "1 item is" : items + " items are", r.Error.Message);
            Assert.Equal(before, await PrintAsync());
        }

        public async Task<Guid> WeekLineAsync(Guid item)
        {
            var entry = Guid.CreateVersion7();
            await Kit.SqlAsync("insert into ai_week_card (user_id, week_start) values ($1, date_trunc('week', now())::date) on conflict do nothing", Anna.Id);
            await Kit.SqlAsync("insert into ai_week_entry (id, user_id, week_start, item_id, reason, days, position) values ($1, $2, date_trunc('week', now())::date, $3, 'late', 3, 1)", entry, Anna.Id, item);
            return entry;
        }
    }

    [Fact]
    public async Task While_the_switch_is_off_no_tool_adds_or_changes_an_item_of_the_list()
    {
        await using var h = await Home.StartAsync(open: false);
        Guid project = Guid.CreateVersion7(), step = Guid.CreateVersion7(), second = Guid.CreateVersion7(), binned = Guid.CreateVersion7(), label = Guid.CreateVersion7();
        await h.Kit.SqlAsync("insert into item (id, owner_id, area_id, title, holds) values ($1, $2, $3, 'Shed', 'project')", project, h.Anna.Id, h.Linked);
        await h.Kit.SqlAsync("insert into item (id, owner_id, parent_id, title, position) values ($1, $3, $4, 'Clear', 1), ($2, $3, $4, 'Paint', 2)", step, second, h.Anna.Id, project);
        await h.Kit.SqlAsync("insert into item (id, owner_id, area_id, title, deleted_at) values ($1, $2, $3, 'Binned', now())", binned, h.Anna.Id, h.Linked);
        await h.Kit.SqlAsync("insert into label (id, owner_id, name, colour) values ($1, $2, 'Phone', 1)", label, h.Anna.Id);
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var line = await h.WeekLineAsync(h.Synced);

        await h.RefusedAsync(h.Svc<AddItem>(), new AddItemInput("New", AreaId: h.Linked), false);
        await h.RefusedAsync(h.Svc<CaptureItem>(), new CaptureInput("Buy milk #Errands"), false);
        await h.RefusedAsync(h.Svc<UpdateItem>(), new UpdateItemInput(h.Synced, 1, Title: "Other"), false);
        await h.RefusedAsync(h.Svc<UpdateItem>(), new UpdateItemInput(h.Loose, 1, AreaId: h.Linked), false);
        await h.RefusedAsync(h.Svc<Complete>(), new CompleteInput(h.Synced, Guid.CreateVersion7(), null), false);
        await h.RefusedAsync(h.Svc<CompleteItems>(), new BulkInput([h.Synced, h.Fresh]), false, 2);
        await h.RefusedAsync(h.Svc<MoveItems>(), new BulkInput([h.Synced], Day: day), false);
        await h.RefusedAsync(h.Svc<SetAreaOfItems>(), new BulkInput([h.Loose], h.Linked), false);
        await h.RefusedAsync(h.Svc<AssignItems>(), new BulkInput([h.Synced], h.Anna.Id), false);
        await h.RefusedAsync(h.Svc<SetItemLabels>(), new ItemLabelsInput(h.Synced, [label]), false);
        await h.RefusedAsync(h.Svc<RestoreItems>(), new RestoreInput([binned], null), false);
        await h.RefusedAsync(h.Svc<ActOnWeekCard>(), new WeekActInput(line, "later"), false);
        // a step belongs to its project's list
        await h.RefusedAsync(h.Svc<AddLine>(), new LineInput(project, "Sweep"), false);
        await h.RefusedAsync(h.Svc<MoveStep>(), new MoveStepInput(second, -1), false);
        await h.RefusedAsync(h.Svc<DeleteLine>(), step, false);
        await h.RefusedAsync(h.Svc<Complete>(), new CompleteInput(step, Guid.CreateVersion7(), null), false);

        // what is in no Google list is not concerned, and a label may go although an item of the list carries it
        Assert.True((await h.ToolAsync(h.Svc<UpdateItem>(), new UpdateItemInput(h.Loose, 1, Title: "Still loose"))).Ok);
        await h.Kit.SqlAsync("insert into item_label (item_id, label_id) values ($1, $2)", h.Synced, label);
        Assert.True((await h.ToolAsync(h.Svc<DeleteLabel>(), label)).Ok);
    }

    [Fact]
    public async Task While_the_switch_is_on_the_tools_write_and_the_change_goes_to_Google()
    {
        await using var h = await Home.StartAsync(open: true);
        Assert.True((await h.ToolAsync(h.Svc<AddItem>(), new AddItemInput("New", AreaId: h.Linked))).Ok);
        Assert.True((await h.ToolAsync(h.Svc<UpdateItem>(), new UpdateItemInput(h.Synced, 1, Title: "Other"))).Ok);
        Assert.True((await h.ToolAsync(h.Svc<CompleteItems>(), new BulkInput([h.Fresh]))).Ok);
        Assert.Equal(3L, await h.Kit.SqlAsync("select count(*) from google_outbox where op = 'upsert'"));
        Assert.Equal(0L, await h.DeletesAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task No_ordinary_tool_deletes_a_task_at_Google_whatever_the_switch_says(bool open)
    {
        await using var h = await Home.StartAsync(open);
        await h.RefusedAsync(h.Svc<SetAreaOfItems>(), new BulkInput([h.Synced], h.Free), true);
        await h.RefusedAsync(h.Svc<SetAreaOfItems>(), new BulkInput([h.Synced]), true);
        await h.RefusedAsync(h.Svc<UpdateItem>(), new UpdateItemInput(h.Synced, 1, AreaId: h.Free), true);
        await h.RefusedAsync(h.Svc<DeleteItem>(), new ItemVersion(h.Synced, 1), true);
        await h.RefusedAsync(h.Svc<DeleteItems>(), new BulkInput([h.Synced]), true);
        await h.RefusedAsync(h.Svc<ActOnWeekCard>(), new WeekActInput(await h.WeekLineAsync(h.Synced), "drop"), true);
        // a line that came from Google is a task of its own there
        Guid parent = Guid.CreateVersion7(), line = Guid.CreateVersion7();
        await h.Kit.SqlAsync("insert into item (id, owner_id, area_id, title, holds) values ($1, $2, $3, 'List', 'checklist')", parent, h.Anna.Id, h.Linked);
        await h.Kit.SqlAsync("insert into item (id, owner_id, area_id, parent_id, title) values ($1, $2, $3, $4, 'Line')", line, h.Anna.Id, h.Linked, parent);
        await h.Kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) values ($1, $2, $3, 'g-line', 'h')", line, h.Anna.Id, h.List);
        await h.RefusedAsync(h.Svc<DeleteLine>(), line, true);
        // an item that never reached Google may leave a list that is opened; from one that is not it needs the yes too
        var fresh = await h.ToolAsync(h.Svc<SetAreaOfItems>(), new BulkInput([h.Fresh], h.Free));
        Assert.Equal(open, fresh.Ok);
        Assert.Equal(0L, await h.DeletesAsync());
    }

    [Fact]
    public async Task Several_items_in_one_call_are_all_or_nothing_and_the_refusal_counts_them()
    {
        await using var h = await Home.StartAsync(open: false);
        await h.RefusedAsync(h.Svc<MoveItems>(), new BulkInput([h.Loose, h.Synced, h.Fresh], Day: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2)), false, 2);
        await h.RefusedAsync(h.Svc<DeleteItems>(), new BulkInput([h.Loose, h.Synced, h.Fresh]), true, 2);
        // one leaves, another comes in: both are said
        var r = await h.ToolAsync(h.Svc<SetAreaOfItems>(), new BulkInput([h.Loose, h.Synced], h.Linked));
        Assert.Equal("google.ai_closed", r.Error!.Code);
        Assert.Contains("2 items are", r.Error.Message);
    }

    [Fact]
    public async Task A_person_on_a_page_notices_nothing()
    {
        await using var h = await Home.StartAsync(open: false);
        Assert.True((await h.PageAsync(h.Svc<UpdateItem>(), new UpdateItemInput(h.Synced, 1, Title: "Mine"))).Ok);
        Assert.True((await h.PageAsync(h.Svc<ActOnWeekCard>(), new WeekActInput(await h.WeekLineAsync(h.Fresh), "drop"))).Ok);
        Assert.Equal(1, (await h.PageAsync(h.Svc<SetAreaOfItems>(), new BulkInput([h.Synced], h.Free))).Value.Changed);
        Assert.Equal(1L, await h.DeletesAsync());
        Assert.Equal(1, (await h.PageAsync(h.Svc<DeleteItems>(), new BulkInput([h.Loose]))).Value.Changed);
    }

    [Fact]
    public async Task The_persons_Undo_of_an_AI_call_may_delete_at_Google_and_the_undo_tool_alone_may_not()
    {
        await using var h = await Home.StartAsync(open: true);
        await ToolUndoTests.FreeAsync(h.Kit, h.Anna.Id, "add_item", "update_item", "undo_add_item", "undo_update_item");
        var (_, line) = await ToolUndoTests.CallAsync(h.Kit, h.Anna, "add_item", new { title = "By the AI", areaId = h.Linked });
        var made = (Guid)(await h.Kit.SqlAsync("select id from item where title = 'By the AI'"))!;
        await h.Kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) values ($1, $2, $3, 'g-made', 'h')", made, h.Anna.Id, h.List);
        var (error, _) = await ToolReadTests.CallAsync(h.Kit, await ToolTests.TokenAsync(h.Kit, h.Anna.Id), "undo_add_item", new { id = made });
        Assert.True(error);
        Assert.Equal(0L, await h.DeletesAsync());
        await ToolUndoTests.UndoAsync(h.Kit, h.Anna, line);
        Assert.Equal(1L, await h.Kit.SqlAsync("select count(*) from google_outbox where op = 'delete' and google_id = 'g-made'"));

        // an item the AI moved into the list goes out again by the person's Undo
        var (_, moved) = await ToolUndoTests.CallAsync(h.Kit, h.Anna, "update_item", new { id = h.Loose, version = 1, areaId = h.Linked });
        await h.Kit.SqlAsync("insert into google_link (item_id, user_id, list_id, google_id, synced_hash) values ($1, $2, $3, 'g-loose', 'h')", h.Loose, h.Anna.Id, h.List);
        Assert.True((await ToolReadTests.CallAsync(h.Kit, await ToolTests.TokenAsync(h.Kit, h.Anna.Id), "undo_update_item", new { id = h.Loose })).Error);
        await ToolUndoTests.UndoAsync(h.Kit, h.Anna, moved);
        Assert.Equal(h.Free, await h.Kit.SqlAsync("select area_id from item where id = $1", h.Loose));
        Assert.Equal(1L, await h.Kit.SqlAsync("select count(*) from google_outbox where op = 'delete' and google_id = 'g-loose'"));
    }

    [Fact]
    public async Task The_two_asking_tools_write_and_take_out_and_never_run_without_the_persons_yes()
    {
        await using var h = await Home.StartAsync(open: false);
        await ToolUndoTests.FreeAsync(h.Kit, h.Anna.Id, "write_google_item", "take_out_of_google");
        var token = await ToolTests.TokenAsync(h.Kit, h.Anna.Id);
        var before = await h.PrintAsync();
        foreach (var (tool, args) in new (string, object)[] { ("write_google_item", new { title = "New", areaId = h.Linked }), ("take_out_of_google", new { ids = new[] { h.Synced } }) })
        {
            var (error, text) = await ToolReadTests.CallAsync(h.Kit, token, tool, args);
            Assert.True(error);
            Assert.Contains("approval_needed", text);
        }
        Assert.Equal(before, await h.PrintAsync());

        var write = h.Svc<WriteGoogleItem>();
        var made = await h.ToolAsync(write, new GoogleItemInput(Title: "New", AreaId: h.Linked));
        Assert.True(made.Ok);
        Assert.True((await h.ToolAsync(write, new GoogleItemInput(h.Synced, 1, Title: "Changed", Done: true))).Ok);
        Assert.Equal("done", await h.Kit.SqlAsync("select state from item where id = $1 and title = 'Changed'", h.Synced));
        Assert.Equal(2L, await h.Kit.SqlAsync("select count(*) from google_outbox where op = 'upsert'"));
        // it changes, it never deletes; and it says what is missing
        await h.RefusedAsync(write, new GoogleItemInput(h.Fresh, 1, AreaId: h.Free), true);
        // all of them are in a Google list, or nothing happens
        var outOf = h.Svc<TakeOutOfGoogle>();
        before = await h.PrintAsync();
        Assert.Equal("google.not_in_list", (await h.ToolAsync(outOf, new TakeOutInput([h.Synced, h.Loose]))).Error!.Code);
        Assert.Equal("google.not_in_list", (await h.ToolAsync(outOf, new TakeOutInput([h.Synced], h.Linked))).Error!.Code);
        Assert.Equal(before, await h.PrintAsync());
        Assert.Equal(2, (await h.ToolAsync(outOf, new TakeOutInput([h.Synced, h.Fresh], h.Free))).Value.Changed);
        Assert.Equal(1L, await h.DeletesAsync());
        Assert.Equal(2L, await h.Kit.SqlAsync("select count(*) from item where area_id = $1 and id <> $2", h.Free, h.Loose));
    }

    [Fact]
    public async Task Another_person_an_item_is_shared_with_does_not_write_to_the_owners_list_through_an_AI()
    {
        await using var h = await Home.StartAsync(open: false);
        var ben = await h.Kit.AddPersonAsync("ben", "member");
        await h.Kit.SqlAsync("insert into item_share (item_id, user_id) values ($1, $2)", h.Synced, ben.Id);
        var asBen = h with { Anna = ben };
        await asBen.RefusedAsync(h.Svc<UpdateItem>(), new UpdateItemInput(h.Synced, 1, Title: "By Ben's AI"), false);
        Assert.False((await asBen.ToolAsync(h.Svc<TakeOutOfGoogle>(), new TakeOutInput([h.Synced]))).Ok);
        Assert.False((await asBen.PageAsync(h.Svc<SaveGoogleAiWrite>(), new AiWriteInput(h.List, true))).Ok);
    }

    [Fact]
    public async Task An_unlink_can_be_taken_back_from_the_toast_and_the_switch_stays_off()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Ben, "ben@example.com", "Errands")).Ok);
        var area = await w.LinkAsync(w.Ben, "Errands");
        var list = (Guid)(await w.Kit.SqlAsync("select id from google_list where user_id = $1 and title = 'Errands'", w.Ben.Id))!;
        await w.Kit.SqlAsync("update google_list set ai_write = true where id = $1", list);
        var gone = await w.Kit.PostAsync("/settings/google", w.Ben.Token, ("do", "unlink"), ("list", list.ToString()), ("area", area.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, gone.StatusCode);
        var undo = $"/settings/google?do=relink&list={list:D}&area={area:D}";
        Assert.Contains(undo, Uri.UnescapeDataString(string.Join(";", gone.Headers.GetValues("Set-Cookie"))));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list where chosen"));

        await w.Kit.PostAsync(undo, w.Anna.Token);                       // not Anna's list
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list where chosen"));
        Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.PostAsync(undo, w.Ben.Token)).StatusCode);
        Assert.Equal(1, await w.CountAsync("select count(*) from google_list where chosen and not ai_write and area_id = $1", area));
    }

    [Fact]
    public async Task Only_the_person_sets_the_switch_on_the_page_and_an_unlink_sets_it_back()
    {
        await using var w = await GoogleWorld.StartAsync();
        Assert.True((await w.ConnectAsync(w.Ben, "ben@example.com", "Errands")).Ok);
        var area = await w.LinkAsync(w.Ben, "Errands");
        var list = (Guid)(await w.Kit.SqlAsync("select id from google_list where user_id = $1 and title = 'Errands'", w.Ben.Id))!;
        Task<object?> On() => w.Kit.SqlAsync("select ai_write from google_list where id = $1", list);
        Assert.Equal(false, await On());
        async Task SetAsync(bool on) => Assert.Equal(HttpStatusCode.SeeOther, (await w.Kit.PostAsync("/settings/google", w.Ben.Token, on ? [("do", "ai_write"), ("list", list.ToString()), ("on", "1")] : [("do", "ai_write"), ("list", list.ToString())])).StatusCode);
        await SetAsync(true);
        Assert.Equal(true, await On());
        await SetAsync(false);
        Assert.Equal(false, await On());
        await SetAsync(true);

        // the AI reads the switch and has no tool to set it
        var token = await ToolTests.TokenAsync(w.Kit, w.Ben.Id);
        Assert.Contains("\"aiMayWrite\":true", (await ToolReadTests.CallAsync(w.Kit, token, "read_settings", new { })).Text.Replace(" ", ""));
        var tools = (await ToolTests.AllAsync(w.Kit, token)).Keys;
        Assert.Contains("write_google_item", tools);
        Assert.DoesNotContain("save_google_ai_write", tools);

        Assert.True((await w.RunAsync(w.Ben.Token, w.Svc<UnlinkGoogleList>(), list)).Ok);
        Assert.Equal(false, await On());
        Assert.False((await w.RunAsync(w.Ben.Token, w.Svc<SaveGoogleAiWrite>(), new AiWriteInput(list, true))).Ok);        // a list that is not linked has no switch
        await w.LinkAsync(w.Ben, "Errands", area);
        Assert.Equal(false, await On());
        await SetAsync(true);
        Assert.True((await w.RunAsync(w.Ben.Token, w.Svc<DeleteArea>(), area)).Ok);
        Assert.Equal(false, await On());

        // another Google account: its lists begin closed
        await w.LinkAsync(w.Ben, "Errands");
        await SetAsync(true);
        Assert.True((await w.ConnectAsync(w.Ben, "other@example.com", "Errands")).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from google_list where user_id = $1 and ai_write", w.Ben.Id));
    }

    [Fact]
    public async Task Every_writing_tool_passes_the_one_place_and_only_a_tool_that_goes_out_may_do_more()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var tools = typeof(AddItem).Assembly.GetTypes().Where(t => ToolMarks.IsTool(t)).Select(t => (Type: t, Service: (IService)kit.App.Services.GetRequiredService(t))).ToList();
        Assert.True(tools.Count > 40);
        foreach (var (type, service) in tools.Where(t => t.Service.Info.Op == Op.Write))
        {
            var guarded = type.BaseType is { IsGenericType: true } b && b.GetGenericTypeDefinition() == typeof(ToolWrite<,>);
            Assert.True(guarded, type.Name + " writes and is no ToolWrite");
            if ((GoogleYes)type.GetProperty(nameof(ToolWrite<None, None>.Yes))!.GetValue(service)! != GoogleYes.None) Assert.True(service.Info.GoesOut, type.Name);
        }
        // a tool that runs outside a transaction is not seen by the guard: these two only talk to Google and touch no item
        Assert.Equal(["RefreshGoogleLists", "SyncGoogleNow"], tools.Where(t => t.Service.Info.Op == Op.Execute).Select(t => t.Type.Name).Order());
    }
}
