using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Todo.Chores;

public sealed record ChoreRequest(string? Name, string? Note, Guid? AreaId, string? Kind, int? N, string? Unit, int? Days, DateOnly? StartsOn, bool? Paused, int? Minutes, int? Version);
/// <summary>Id: made by the page (UUID v7), so the same request twice makes one completion.</summary>
public sealed record DoneRequest(Guid? Id, DateOnly? On, string? Note);
/// <summary>A removed completion put back as it was (the undo of a removal).</summary>
public sealed record RestoreRequest(DateOnly? DoneOn, DateTimeOffset? DoneAt, DateTimeOffset? EnteredAt, DateOnly? DueOn, string? Source, string? Note);
public sealed record PauseRequest(bool? Paused);

/// <summary>A chore as the page sees it: the stored chore, its due day and state worked out for today, and its numbers.</summary>
public sealed record ChoreDto(
    Guid Id, string Name, string Note, Guid? AreaId, string? AreaName, string? AreaIcon, int? AreaCat,
    Rule Rule, DateOnly StartsOn, bool Paused, int? Minutes, int Version,
    DateOnly Due, string State, int Late, DateOnly? LastOn, int Count30, int Count90, int Count365, int Total);

public sealed record MonthCount(DateOnly Month, int Count);
public sealed record ChoreDetail(ChoreDto Chore, double? UsualGap, IReadOnlyList<MonthCount> Months, IReadOnlyList<Completion> Completions, string? Next, DateOnly Today);

/// <summary>
/// /api/today, /api/chores and /api/completions (docs/ARCHITECTURE.md, section 6). The pattern of every endpoint: the person from <c>ctx.Person()</c>
/// (the guard checked the session, SEC-03), the input through a <see cref="Validator"/> (FORM-02), the store names the owner (DATA-03),
/// an expected failure is an <see cref="Error"/> with a code (CODE-04).
/// </summary>
internal static class ChoreEndpoints
{
    public const int MaxName = 120, MaxNote = 2000, MaxDoneNote = 500, MaxBack = 3 * 365, MaxToday = 200;

    public static ChoreDto Dto(ChoreRow c, DateOnly today)
    {
        var due = Recurrence.Next(c.Rule, c.StartsOn, c.LastDoneOn, c.LastDueOn);
        var state = Recurrence.StateOf(due, today, c.Paused);
        return new(c.Id, c.Name, c.Note, c.AreaId, c.AreaName, c.AreaIcon, c.AreaCat, c.Rule, c.StartsOn, c.Paused, c.Minutes, c.Version,
            due, state, state == "overdue" ? today.DayNumber - due.DayNumber : 0, c.LastDoneOn, c.Count30, c.Count90, c.Count365, c.Total);
    }

    public static void MapChores(this IEndpointRouteBuilder app)
    {
        // what is due: overdue, today and the next 7 days, the most urgent first
        app.MapGet("/api/today", async (HttpContext ctx, ChoreStore chores, PersonDay day) =>
        {
            var me = ctx.Person().UserId;
            var today = PersonDay.TodayIn(await day.ZoneAsync(me, ctx.RequestAborted), day.Now);
            var due = (await chores.AllAsync(me, today, ctx.RequestAborted)).Select(c => Dto(c, today))
                .Where(c => c.State is "overdue" or "due" or "soon").OrderBy(c => c.Due).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            // clamped (LIST-01): the most urgent first; more says that the rest stands in the list of all chores
            return Results.Ok(new { today, items = due.Take(MaxToday), more = due.Count > MaxToday });
        });

        app.MapGet("/api/chores", async (int? limit, string? cursor, Guid? area, HttpContext ctx, ChoreStore chores, PersonDay day) =>
        {
            var me = ctx.Person().UserId;
            var today = PersonDay.TodayIn(await day.ZoneAsync(me, ctx.RequestAborted), day.Now);
            var page = await chores.PageAsync(me, today, PageRequest.From(limit, cursor), area, ctx.RequestAborted);
            return Results.Ok(new { items = page.Items.Select(c => Dto(c, today)), next = page.Next, today });
        });

        app.MapGet("/api/chores/{id:guid}", async (Guid id, HttpContext ctx, ChoreStore chores, PersonDay day) =>
        {
            var me = ctx.Person().UserId;
            var today = PersonDay.TodayIn(await day.ZoneAsync(me, ctx.RequestAborted), day.Now);
            if (await chores.FindAsync(me, id, today, ctx.RequestAborted) is not { } c) return Error.NotFound().ToHttp();
            var days = await chores.DaysAsync(me, id, ctx.RequestAborted);
            var history = await chores.CompletionsAsync(me, id, PageRequest.From(50, null), ctx.RequestAborted);
            return Results.Ok(new ChoreDetail(Dto(c, today), ChoreStats.UsualGap(days, today),
                ChoreStats.PerMonth(days, today).Select(m => new MonthCount(m.Month, m.Count)).ToList(), history.Items, history.Next, today));
        });

        app.MapGet("/api/chores/{id:guid}/completions", async (Guid id, int? limit, string? cursor, HttpContext ctx, ChoreStore chores) =>
        {
            var page = await chores.CompletionsAsync(ctx.Person().UserId, id, PageRequest.From(limit, cursor), ctx.RequestAborted);
            return Results.Ok(new { items = page.Items, next = page.Next });
        });

        app.MapPost("/api/chores", async (ChoreRequest body, HttpContext ctx, ChoreStore chores, PersonDay day) =>
        {
            var me = ctx.Person().UserId;
            var today = PersonDay.TodayIn(await day.ZoneAsync(me, ctx.RequestAborted), day.Now);
            var (input, error) = await CheckAsync(body, me, today, chores, ctx.RequestAborted);
            if (error is not null) return error.ToHttp();
            var id = await chores.CreateAsync(me, input, ctx.RequestAborted);
            return Results.Ok(Dto((await chores.FindAsync(me, id, today, ctx.RequestAborted))!, today));
        });

        app.MapPut("/api/chores/{id:guid}", async (Guid id, ChoreRequest body, HttpContext ctx, ChoreStore chores, PersonDay day) =>
        {
            var me = ctx.Person().UserId;
            var today = PersonDay.TodayIn(await day.ZoneAsync(me, ctx.RequestAborted), day.Now);
            var (input, error) = await CheckAsync(body, me, today, chores, ctx.RequestAborted);
            if (error is not null) return error.ToHttp();
            if (body.Version is not { } version) return Error.Invalid("invalid", "version is missing.").ToHttp();
            switch (await chores.UpdateAsync(me, id, version, input, ctx.RequestAborted))
            {
                case Change.NotFound: return Error.NotFound().ToHttp();
                case Change.Stale: return Error.Conflict("chore.changed", "The chore changed meanwhile.").ToHttp();
            }
            return Results.Ok(Dto((await chores.FindAsync(me, id, today, ctx.RequestAborted))!, today));
        });

        app.MapPut("/api/chores/{id:guid}/paused", async (Guid id, PauseRequest body, HttpContext ctx, ChoreStore chores) =>
            body.Paused is not { } paused ? Error.Invalid("invalid", "paused is missing.").ToHttp()
            : await chores.SetPausedAsync(ctx.Person().UserId, id, paused, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());

        // version: what the page showed; a chore that changed meanwhile (a tick on another device) is not deleted, the person decides again
        app.MapDelete("/api/chores/{id:guid}", async (Guid id, int? version, HttpContext ctx, ChoreStore chores) =>
            await chores.DeleteAsync(ctx.Person().UserId, id, version ?? 0, ctx.RequestAborted) switch
            {
                Change.NotFound => Error.NotFound().ToHttp(),
                Change.Stale => Error.Conflict("chore.changed", "The chore changed meanwhile.").ToHttp(),
                _ => Results.NoContent(),
            });

        // ticks off: without a day it is today (a tap), with an earlier day it is entered afterwards (not in the future, at most three years back).
        // A paused chore can be ticked off too (the history is what happened); it stays paused.
        app.MapPost("/api/chores/{id:guid}/done", async (Guid id, DoneRequest? body, HttpContext ctx, ChoreStore chores, PersonDay day) =>
        {
            var me = ctx.Person().UserId;
            var zone = await day.ZoneAsync(me, ctx.RequestAborted);
            var now = day.Now;
            var today = PersonDay.TodayIn(zone, now);
            var v = new Validator();
            if (body?.Id is not { } cid || cid == Guid.Empty) v.Fail("id", Validator.Required);
            var note = v.OptionalText("note", body?.Note, MaxDoneNote, multiline: true);
            var on = body?.On;
            if (on is { } d && (d > today || d.DayNumber < today.DayNumber - MaxBack)) v.Fail("on", Validator.OutOfRange);
            if (v.Error is { } error) return error.ToHttp();
            if (await chores.FindAsync(me, id, today, ctx.RequestAborted) is not { } c) return Error.NotFound().ToHttp();
            var later = on is { } past && past != today;
            var doneOn = on ?? today;
            // the due day it settles: for a tap the day it is due now (an early tick settles the coming day), for an entry afterwards
            // the day it was due as the history stood before that day (so Thursday is late for Monday, not early for next Monday)
            // (a day before the chore's first day settles nothing: the chore was not due yet, and a settled day after it would push the rhythm on)
            DateOnly? dueOn;
            if (!later) dueOn = Recurrence.Next(c.Rule, c.StartsOn, c.LastDoneOn, c.LastDueOn);
            else if (doneOn < c.StartsOn) dueOn = null;
            else { var (done, due) = await chores.StandBeforeAsync(me, id, doneOn, ctx.RequestAborted); dueOn = Recurrence.Next(c.Rule, c.StartsOn, done, due); }
            var k = new Completion(body!.Id!.Value, doneOn, later ? PersonDay.NoonOf(doneOn, zone) : now, now, dueOn, later ? "later" : "tap", note);
            return await chores.CompleteAsync(me, id, k, ctx.RequestAborted) switch
            {
                Change.NotFound => Error.NotFound().ToHttp(),
                Change.Stale => Error.Conflict("completion.taken", "This id belongs to another completion.").ToHttp(),
                _ => Results.Ok(new { chore = Dto((await chores.FindAsync(me, id, today, ctx.RequestAborted))!, today), completion = k.Id }),
            };
        });

        // the undo of a removal: the same row back, as it was
        app.MapPut("/api/chores/{id:guid}/completions/{cid:guid}", async (Guid id, Guid cid, RestoreRequest body, HttpContext ctx, ChoreStore chores, PersonDay day) =>
        {
            var me = ctx.Person().UserId;
            var now = day.Now;
            var today = PersonDay.TodayIn(await day.ZoneAsync(me, ctx.RequestAborted), now);
            var v = new Validator();
            var note = v.OptionalText("note", body.Note, MaxDoneNote, multiline: true);
            // only what the page itself writes; calendar writes through its own door (milestone 4)
            var source = v.OneOf("source", body.Source, ["tap", "later"]);
            if (body.DoneOn is not { } doneOn || doneOn > today.AddDays(1) || doneOn.DayNumber < today.DayNumber - MaxBack) { v.Fail("doneOn", Validator.OutOfRange); doneOn = today; }
            if (body.DueOn is { } dueOn && (dueOn.DayNumber > today.DayNumber + 366 || dueOn.DayNumber < today.DayNumber - MaxBack)) v.Fail("dueOn", Validator.OutOfRange);
            if (body.DoneAt is not { } doneAt || doneAt > now.AddMinutes(5)) { v.Fail("doneAt", Validator.OutOfRange); doneAt = now; }
            if (body.EnteredAt is not { } enteredAt || enteredAt > now.AddMinutes(5)) { v.Fail("enteredAt", Validator.OutOfRange); enteredAt = now; }
            if (v.Error is { } error) return error.ToHttp();
            var k = new Completion(cid, doneOn, doneAt, enteredAt, body.DueOn, source, note);
            return await chores.CompleteAsync(me, id, k, ctx.RequestAborted) switch
            {
                Change.NotFound => Error.NotFound().ToHttp(),
                Change.Stale => Error.Conflict("completion.taken", "This id belongs to another completion.").ToHttp(),
                _ => Results.NoContent(),
            };
        });

        app.MapDelete("/api/completions/{id:guid}", async (Guid id, HttpContext ctx, ChoreStore chores) =>
            await chores.DeleteCompletionAsync(ctx.Person().UserId, id, ctx.RequestAborted) is not null ? Results.NoContent() : Error.NotFound().ToHttp());
    }

    private static async Task<(ChoreInput, Error?)> CheckAsync(ChoreRequest b, Guid me, DateOnly today, ChoreStore chores, CancellationToken ct)
    {
        var v = new Validator();
        var name = v.Text("name", b.Name, MaxName);
        var note = v.OptionalText("note", b.Note, MaxNote, multiline: true);
        var kind = v.OneOf("kind", b.Kind ?? "after", Rule.Kinds);
        var n = v.Int("n", b.N ?? 1, 1, 365);
        var unit = kind == "weekdays" ? "week" : v.OneOf("unit", b.Unit ?? "day", Rule.Units);
        var days = kind == "weekdays" ? v.Int("days", b.Days, 1, 127) : 0;
        var starts = b.StartsOn ?? today;
        if (Math.Abs(starts.DayNumber - today.DayNumber) > 3650) v.Fail("startsOn", Validator.OutOfRange);
        int? minutes = b.Minutes is null ? null : v.Int("minutes", b.Minutes, 1, 600);
        if (b.AreaId is { } area && !await chores.AreaIsMineAsync(me, area, ct)) v.Fail("areaId", Validator.NotValid);
        return (new ChoreInput(name, note, b.AreaId, new Rule(kind, n, unit, days), starts, b.Paused ?? false, minutes), v.Error);
    }
}
