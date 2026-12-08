using System.Globalization;
using System.Text;
using System.Text.Json;
using Base.Core;

namespace Todo.Logic;

/// <summary>A person of calendar 0.2.0 (its own local account): the id and the name the export carries.</summary>
public sealed record CalPerson(Guid Id, string Name);

/// <summary>An area of calendar: its person, its name and its colour (todo has symbols, not colours: the hue is read and not kept).</summary>
public sealed record CalArea(Guid Id, Guid PersonId, string Name, int Hue);

/// <summary>A task of calendar. <see cref="State"/> is open, done or dropped; <see cref="DoneAt"/> is set for a done one (else the day it was last changed). The source of a task (hand, Google Tasks, another app) is checked and not kept.</summary>
public sealed record CalTask(
    Guid Id, Guid PersonId, Guid? AreaId, string Title, string Note, int Minutes, int? MinPartMinutes, bool Splittable, DateOnly? DueOn, DateOnly? NotBefore,
    int Priority, string State, DateTimeOffset? DoneAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>What the preview says of one calendar person: how many tasks of each state and how many areas.</summary>
public sealed record CalCounts(CalPerson Person, int Open, int Done, int Dropped, int Areas);

/// <summary>The export of calendar 0.2.0's tasks (<c>scripts/export-tasks.sql</c> there, version 1), read and checked. <see cref="Shortened"/> counts the texts that were longer than todo allows and were cut.</summary>
public sealed record CalendarExport(DateTimeOffset ExportedAt, CalPerson[] People, CalArea[] Areas, CalTask[] Tasks, int Shortened)
{
    public CalCounts[] Counts() =>
        [.. People.Select(p => new CalCounts(p, Tasks.Count(t => t.PersonId == p.Id && t.State == "open"), Tasks.Count(t => t.PersonId == p.Id && t.State == "done"),
            Tasks.Count(t => t.PersonId == p.Id && t.State == "dropped"), Areas.Count(a => a.PersonId == p.Id)))];
}

/// <summary>
/// Reads the file of calendar's one-time export (docs/DECISIONS.md, 2026-12-04): JSON only, version 1, a hard size cap, strict shapes. <c>{ version, exportedAt, people: [{id, name}], areas: [{id, personId, name, hue}],
/// tasks: [{id, personId, areaId?, title, note, minutes, minPartMinutes, splittable, dueOn?, notBefore?, priority, state, source, sourceApp?, sourceRef?, doneAt?, createdAt, updatedAt}] }</c>, a field without a value left out.
/// Pure (no database): the same function checks the file for the preview and again at the import. A failure is one of five codes with a text: <c>calendar.file_big</c>, <c>calendar.file_json</c>, <c>calendar.file_version</c>,
/// <c>calendar.file_shape</c> (the message names the place), <c>calendar.file_many</c>. A text longer than todo allows is cut and counted, a number out of todo's range is moved into it (minutes 1 to 600, a part never above the size,
/// priority 1 to 3); an unknown field is ignored.
/// </summary>
public static class CalendarFile
{
    public const int MaxBytes = 1024 * 1024;
    public const int MaxPeople = 50;
    public const int MaxAreas = 2000;
    public const int MaxTasks = 20000;
    public const int TitleMax = 200, NoteMax = 2000, AreaNameMax = 60;

    private sealed class Problem(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private static Problem Shape(string where) => new("calendar.file_shape", "The file is not calendar's export: " + where + ".");

    public static Result<CalendarExport> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Error.Invalid("calendar.file_json", "The file is empty.");
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes) return new Error(ErrorKind.TooLarge, "calendar.file_big", "The file is too large.");
        text = text.TrimStart('﻿');
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow }); }
        catch (JsonException) { return Error.Invalid("calendar.file_json", "The file is not JSON."); }
        using (doc)
        {
            try { return Read(doc.RootElement); }
            catch (Problem p) { return Error.Invalid(p.Code, p.Message); }
        }
    }

    private static CalendarExport Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw Shape("the top is not an object");
        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v)) throw Shape("no version");
        if (v != 1) throw new Problem("calendar.file_version", "Only version 1 of the export is known.");
        var cut = 0;
        var exportedAt = Time(root, "exportedAt", "exportedAt", required: false) ?? DateTimeOffset.UnixEpoch;

        var people = Array(root, "people", MaxPeople).Select((e, k) => new CalPerson(Id(e, "id", $"people[{k}]"), Text(e, "name", 1, 100, $"people[{k}]", ref cut)!)).ToArray();
        var peopleIds = new HashSet<Guid>(people.Select(p => p.Id));
        if (peopleIds.Count != people.Length) throw Shape("a person twice");

        var areas = Array(root, "areas", MaxAreas).Select((e, k) =>
        {
            var at = $"areas[{k}]";
            var person = Id(e, "personId", at);
            if (!peopleIds.Contains(person)) throw Shape(at + " names a person that is not in the file");
            return new CalArea(Id(e, "id", at), person, Text(e, "name", 1, AreaNameMax, at, ref cut)!, Number(e, "hue", at, 0, 360, 0));
        }).ToArray();
        var areaById = new Dictionary<Guid, CalArea>();
        foreach (var a in areas) if (!areaById.TryAdd(a.Id, a)) throw Shape("an area twice");

        var taskIds = new HashSet<Guid>();
        var tasks = new List<CalTask>();
        foreach (var (e, k) in Array(root, "tasks", MaxTasks).Select((e, k) => (e, k)))
        {
            var at = $"tasks[{k}]";
            var id = Id(e, "id", at);
            if (!taskIds.Add(id)) throw Shape("a task twice");
            var person = Id(e, "personId", at);
            if (!peopleIds.Contains(person)) throw Shape(at + " names a person that is not in the file");
            Guid? area = null;
            if (e.TryGetProperty("areaId", out var areaValue) && areaValue.ValueKind != JsonValueKind.Null)
            {
                area = Id(e, "areaId", at);
                if (!areaById.TryGetValue(area.Value, out var found) || found.PersonId != person) throw Shape(at + " names an area that is not the person's");
            }
            var state = Text(e, "state", 1, 20, at, ref cut)!;
            if (state is not ("open" or "done" or "dropped")) throw Shape(at + " has a state that is none of open, done, dropped");
            var minutes = Number(e, "minutes", at, 1, 600, null, clamp: true);
            int? part = e.TryGetProperty("minPartMinutes", out var pv) && pv.ValueKind == JsonValueKind.Number ? Math.Clamp(Number(e, "minPartMinutes", at, 1, 600, null, clamp: true), 1, minutes) : null;
            var updated = Time(e, "updatedAt", at, required: true)!.Value;
            var created = Time(e, "createdAt", at, required: true)!.Value;
            var doneAt = Time(e, "doneAt", at, required: false);
            if (state == "done") doneAt ??= updated;
            else doneAt = null;
            tasks.Add(new CalTask(id, person, area, Text(e, "title", 1, TitleMax, at, ref cut)!, Text(e, "note", 0, NoteMax, at, ref cut, required: false) ?? "", minutes, part,
                Bool(e, "splittable", at), Day(e, "dueOn", at), Day(e, "notBefore", at), Number(e, "priority", at, 1, 3, 2, clamp: true), state, doneAt, created, updated));
        }
        return new CalendarExport(exportedAt, people, areas, [.. tasks], cut);
    }

    private static IEnumerable<JsonElement> Array(JsonElement o, string name, int max)
    {
        if (!o.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array) throw Shape($"no list '{name}'");
        if (a.GetArrayLength() > max) throw new Problem("calendar.file_many", $"More than {max} entries in '{name}'.");
        return a.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Object ? e : throw Shape($"an entry of '{name}' is not an object")).ToList();
    }

    private static Guid Id(JsonElement o, string name, string at) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && Guid.TryParse(p.GetString(), out var id) && id != Guid.Empty ? id : throw Shape($"{at}.{name} is not an id");

    /// <summary>A text, trimmed; longer than <paramref name="max"/> it is cut (and counted). Required and empty is a shape error; <paramref name="min"/> 0 allows an empty note.</summary>
    private static string? Text(JsonElement o, string name, int min, int max, string at, ref int cut, bool required = true)
    {
        if (!o.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return required ? throw Shape($"{at}.{name} is missing") : null;
        if (p.ValueKind != JsonValueKind.String) throw Shape($"{at}.{name} is not a text");
        var s = p.GetString()!.Trim();
        if (s.Length < min) throw Shape($"{at}.{name} is empty");
        if (s.Length > max) { s = TrimEnd(s[..max]); cut++; }
        return s;
    }

    /// <summary>A cut must not leave half of a surrogate pair behind.</summary>
    private static string TrimEnd(string s) => s.Length > 0 && char.IsHighSurrogate(s[^1]) ? s[..^1] : s;

    private static int Number(JsonElement o, string name, string at, int min, int max, int? fallback, bool clamp = false)
    {
        if (!o.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return fallback ?? throw Shape($"{at}.{name} is missing");
        if (p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var n)) throw Shape($"{at}.{name} is not a whole number");
        return clamp ? Math.Clamp(n, min, max) : n >= min && n <= max ? n : throw Shape($"{at}.{name} is out of range");
    }

    private static bool Bool(JsonElement o, string name, string at) =>
        !o.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null ? false : p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : throw Shape($"{at}.{name} is not true or false");

    /// <summary>A day or a time outside these years is a mistake of the file (a zero date, a far future), refused with the field named, never left to the database.</summary>
    private const int MinYear = 2000, MaxYear = 2100;

    private static DateOnly? Day(JsonElement o, string name, string at)
    {
        if (!o.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return null;
        return p.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(p.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? (d.Year is >= MinYear and <= MaxYear ? d : throw Shape($"{at}.{name} is out of range")) : throw Shape($"{at}.{name} is not a day");
    }

    private static DateTimeOffset? Time(JsonElement o, string name, string at, bool required)
    {
        if (!o.TryGetProperty(name, out var p) || p.ValueKind == JsonValueKind.Null) return required ? throw Shape($"{at}.{name} is missing") : null;
        return p.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(p.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? (t.UtcDateTime.Year is >= MinYear and <= MaxYear ? t.ToUniversalTime() : throw Shape($"{at}.{name} is out of range")) : throw Shape($"{at}.{name} is not a time");
    }
}
