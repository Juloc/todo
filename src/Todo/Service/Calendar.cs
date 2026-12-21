using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Todo.Data;
using Todo.Logic;
using PersonRow = Todo.Data.PersonRow;

namespace Todo.Services;

/// <summary>
/// What a person's page of calendar settings shows: whether "Plan my items in the calendar" is on, whether the person signs in through the hub (calendar finds a person by the hub's <c>sub</c> only, never a local account), and whether an app
/// that holds the scope <c>plan</c> is connected at all.
/// </summary>
public sealed record PlanSwitch(bool On, bool Hub, bool Connected);

/// <summary>The person's switch and what it needs (docs/ARCHITECTURE.md, section 9). Any adult reads their own.</summary>
[NoTool("the switch that hands a person's items to another app is the person's own decision on the page")]
public sealed class ReadPlanSwitch : Service<None, PlanSwitch>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override ValueTask<Result<PlanSwitch>> Run(Call<None> c) => ReadAsync(c);

    /// <summary>The read itself, for the page's service and for <see cref="ReadSettings"/>.</summary>
    internal static async ValueTask<Result<PlanSwitch>> ReadAsync(Call<None> c) =>
        (await c.Sql.QueryAsync("""
            select exists (select 1 from person_plan where user_id = $1), exists (select 1 from users where id = $1 and hub_sub is not null),
                   exists (select 1 from connected_apps where revoked_at is null and $2 = any(scopes))
            """, r => new PlanSwitch(r.GetBoolean(0), r.GetBoolean(1), r.GetBoolean(2)), c.Ct, c.UserId, PlanDoor.Scope))[0];
}

/// <summary>Turns "Plan my items in the calendar" on or off for the caller. Off is the default; it changes nothing but whether the door of calendar answers for this person.</summary>
[NoTool("the switch that hands a person's items to another app is the person's own decision on the page")]
public sealed class SavePlanSwitch : Service<bool, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.read");

    protected override async ValueTask<Result<None>> Run(Call<bool> c)
    {
        if (c.In) await c.Tx.ExecAsync("insert into person_plan (user_id) values ($1) on conflict do nothing", c.Ct, c.UserId);
        else await c.Tx.ExecAsync("delete from person_plan where user_id = $1", c.Ct, c.UserId);
        return new None();
    }
}

/// <summary>Keeps the file of calendar's export while the administrator looks at its preview: checked at once (a wrong file is told before anything is kept), one per administrator, a day at most.</summary>
[NoTool("the import of calendar's tasks is a once-only step of an administrator on the page")]
public sealed class StageCalendarImport : Service<string, Guid>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<Guid>> Run(Call<string> c)
    {
        var parsed = CalendarFile.Parse(c.In);
        if (!parsed.Ok) return parsed.Error!;
        await c.Tx.ExecAsync("delete from calendar_import where user_id = $1 or created_at < now() - interval '1 day'", c.Ct, c.UserId);
        var id = Ids.New();
        await c.Tx.ExecAsync("insert into calendar_import (id, user_id, body) values ($1, $2, $3)", c.Ct, id, c.UserId, c.In);
        return id;
    }
}

/// <summary>What the preview shows: the counts per calendar person, how many tasks are in todo already (an earlier import), the texts that were cut, and the people of the household a calendar person can be mapped to.</summary>
public sealed record ImportPreview(Guid Stage, DateTimeOffset ExportedAt, CalCounts[] Counts, int AlreadyThere, int Shortened, PersonRow[] People);

/// <summary>The preview of a staged file: it is parsed again, nothing is written. Another administrator's file, an old one and a missing one are all "not found".</summary>
[NoTool("the import of calendar's tasks is a once-only step of an administrator on the page")]
public sealed class ReadCalendarImport : Service<Guid, ImportPreview>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<ImportPreview>> Run(Call<Guid> c)
    {
        // one trip: the staged file, the keys already in todo, and the people a calendar person can be mapped to
        var batch = c.Sql.Batch();
        var body = batch.Add("select body from calendar_import where id = $1 and user_id = $2 and created_at > now() - interval '1 day'", r => r.GetString(0), c.In, c.UserId);
        var there = batch.Add("select imported_from from item where imported_from like 'calendar:%'", r => r.GetString(0));
        var people = batch.Add($"select u.id, u.name from users u where {Family.Person} order by lower(u.name), u.id", r => new PersonRow(r.GetGuid(0), r.GetString(1)));
        await batch.RunAsync(c.Ct);
        if (body.Items.Count == 0) return Error.NotFound();
        var parsed = CalendarFile.Parse(body.Items[0]);
        if (!parsed.Ok) return parsed.Error!;
        var file = parsed.Value;
        var known = new HashSet<string>(there.Items, StringComparer.Ordinal);
        return new ImportPreview(c.In, file.ExportedAt, file.Counts(), file.Tasks.Count(t => t.State != "dropped" && known.Contains(CalendarImport.Key(t.Id))), file.Shortened, [.. people.Items]);
    }
}

/// <param name="Stage">The staged file.</param>
/// <param name="Map">For each calendar person to import, the person of the household their tasks go to; a calendar person who is not in it is skipped.</param>
public sealed record RunImportInput(Guid Stage, IReadOnlyDictionary<Guid, Guid> Map);

/// <summary>What an import did: tasks made (and how many of those were done), tasks that were in todo already, dropped tasks and tasks of skipped people left out, areas made.</summary>
public sealed record ImportResult(int Items, int Done, int AlreadyThere, int Dropped, int Skipped, int Areas);

/// <summary>The import of calendar 0.2.0's tasks (docs/DECISIONS.md, 2026-12-04), once, by an administrator with a fresh confirmation; see <see cref="CalendarImport"/>.</summary>
[NoTool("the import of calendar's tasks is a once-only step of an administrator on the page")]
public sealed class RunCalendarImport(Zones zones) : Service<RunImportInput, ImportResult>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin) { StepUp = "calendar.import" };

    protected override async ValueTask<Result<ImportResult>> Run(Call<RunImportInput> c)
    {
        var body = await c.Tx.QueryAsync("select body from calendar_import where id = $1 and user_id = $2 and created_at > now() - interval '1 day' for update", r => r.GetString(0), c.Ct, c.In.Stage, c.UserId);
        if (body.Count == 0) return Error.NotFound();
        var parsed = CalendarFile.Parse(body[0]);
        if (!parsed.Ok) return parsed.Error!;
        var result = await CalendarImport.RunAsync(c.Tx, zones, parsed.Value, c.In.Map, c.Ct);
        if (!result.Ok) return result;
        await c.Tx.ExecAsync("delete from calendar_import where id = $1 or created_at < now() - interval '1 day'", c.Ct, c.In.Stage);
        return result;
    }
}

/// <summary>The write of the import, in the transaction of its service (SVC-01): each task of a mapped calendar person becomes a private item of the person it is mapped to.</summary>
internal static class CalendarImport
{
    /// <summary>The key an imported item keeps of calendar's id: the second import finds it and changes nothing.</summary>
    public static string Key(Guid taskId) => "calendar:" + taskId.ToString("D");

    public static async ValueTask<Result<ImportResult>> RunAsync(SqlTx tx, Zones zones, CalendarExport file, IReadOnlyDictionary<Guid, Guid> map, CancellationToken ct)
    {
        var people = new HashSet<Guid>(file.People.Select(p => p.Id));
        foreach (var from in map.Keys)
            if (!people.Contains(from)) return Invalid("map", "unknown");
        if (!await Family.AllPeopleAsync(tx, [.. map.Values], ct)) return Invalid("map", Validator.NotValid);

        var zoneOf = new Dictionary<Guid, TimeZoneInfo>();
        var areaOf = new Dictionary<Guid, Guid>();
        int made = 0, done = 0, there = 0, dropped = 0, skipped = 0, areasMade = 0;
        Guid? last = null;

        // the areas first: a private area of the person, the one of the same name when there is one (without regard to case)
        foreach (var a in file.Areas)
        {
            if (!map.TryGetValue(a.PersonId, out var owner)) continue;
            var existing = await tx.QueryAsync("select id from area where owner_id = $1 and lower(name) = lower($2)", r => r.GetGuid(0), ct, owner, a.Name);
            if (existing.Count > 0) { areaOf[a.Id] = existing[0]; continue; }
            var id = Ids.New();
            await tx.ExecAsync("insert into area (id, owner_id, name) values ($1, $2, $3)", ct, id, owner, a.Name);
            areaOf[a.Id] = id;
            areasMade++;
        }

        foreach (var t in file.Tasks)
        {
            if (!map.TryGetValue(t.PersonId, out var owner)) { skipped++; continue; }
            if (t.State == "dropped") { dropped++; continue; }
            var id = Ids.New();
            Guid? itemArea = t.AreaId is { } ta && areaOf.TryGetValue(ta, out var mapped) ? mapped : null;
            var inserted = await tx.QueryAsync("""
                insert into item (id, owner_id, area_id, title, note, due_on, minutes, min_part_minutes, splittable, not_before, priority, state, created_by, created_at, updated_at, imported_from)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $2, $13, $14, $15)
                on conflict (imported_from) where imported_from is not null do nothing returning id
                """, r => r.GetGuid(0), ct, id, owner, itemArea, t.Title, t.Note, t.DueOn, (short)t.Minutes, (short?)t.MinPartMinutes, t.Splittable,
                t.NotBefore, (short)t.Priority, t.State, t.CreatedAt, t.UpdatedAt, Key(t.Id));
            if (inserted.Count == 0) { there++; continue; }
            made++;
            last = id;
            if (t.State != "done") continue;
            // a done task is one completion, by its person, at the moment calendar says
            if (!zoneOf.TryGetValue(owner, out var zone)) zoneOf[owner] = zone = await Items.ZoneOfAsync(tx, zones, owner, ct);
            var at = t.DoneAt ?? t.UpdatedAt;
            await tx.ExecAsync("insert into completion (id, item_id, done_by, done_on, done_at, entered_at, due_on, source) values ($1, $2, $3, $4, $5, now(), $6, 'calendar')", ct,
                Ids.New(), id, owner, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime), at, t.DueOn);
            done++;
        }
        // the last statement: a reset in the change log, so calendar reads everything again. The import may run long, and rows of a long transaction can come to light behind a cursor that was handed out meanwhile.
        if (last is { } item) await tx.ExecAsync("select plan_log($1, true)", ct, item);
        return new ImportResult(made, done, there, dropped, skipped, areasMade);
    }

    private static Error Invalid(string field, string code) => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = code });
}
