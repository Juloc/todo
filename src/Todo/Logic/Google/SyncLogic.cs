using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Todo.Google;

/// <summary>
/// The fields a pair of item and task is compared by (docs/GOOGLE-SYNC.md, section 2): title, note, the due day and done. Nothing else is synced, so nothing else can differ.
/// </summary>
public sealed record SyncFields(string Title, string Note, DateOnly? Due, bool Done)
{
    /// <summary>The hash both sides agreed on last (<c>google_link.synced_hash</c>). Equal fields give equal hashes; the length of each part is part of the text, so no two field sets share one.</summary>
    public string Fingerprint()
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{Title.Length}:{Title}|{Note.Length}:{Note}|{(Due is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "-")}|{(Done ? 1 : 0)}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }
}

/// <summary>One task as Google sent it, reduced to what is used. Text is already cleaned and cut.</summary>
public sealed record GoogleTask(string Id, string Title, string Notes, DateOnly? Due, bool Completed, DateTimeOffset? CompletedAt, DateTimeOffset Updated, bool Deleted, bool Hidden, string? ParentId)
{
    public SyncFields Fields => new(Title, Notes, Due, Completed);
}

/// <summary>Text from outside: control, format (bidi) and separator characters removed, cut by whole characters (never in the middle of a surrogate pair).</summary>
public static class GoogleText
{
    public static string Clean(string? text, int max, bool multiline = false)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(Math.Min(text.Length, max));
        var count = 0;
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (count >= max) break;
            var cat = Rune.GetUnicodeCategory(rune);
            if (multiline && (rune.Value == '\n' || rune.Value == '\t')) { sb.Append(rune.ToString()); count++; continue; }
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate) continue;
            sb.Append(rune.ToString());
            count++;
        }
        return sb.ToString().Trim();
    }
}

/// <summary>Who wins when a pair differs.</summary>
public enum Winner { Nobody, Google, Todo }

public static class Conflicts
{
    /// <summary>
    /// Last change wins by updated time (section 2). A side "changed" when its fields hash differently from what both agreed on. One side only: that side. Both: the newer
    /// <paramref name="googleUpdated"/> or <paramref name="todoUpdated"/> wins completely; equal times: Todo.
    /// </summary>
    public static (Winner Winner, bool Conflict) Decide(string syncedHash, SyncFields google, SyncFields todo, DateTimeOffset googleUpdated, DateTimeOffset todoUpdated)
    {
        var g = google.Fingerprint() != syncedHash;
        var t = todo.Fingerprint() != syncedHash;
        if (!g && !t) return (Winner.Nobody, false);
        if (g && !t) return (Winner.Google, false);
        if (t && !g) return (Winner.Todo, false);
        // both changed: if they changed to the same thing there is nothing to decide
        if (google.Fingerprint() == todo.Fingerprint()) return (Winner.Google, false);
        return (googleUpdated > todoUpdated ? Winner.Google : Winner.Todo, true);
    }
}

/// <summary>Reading and writing the JSON of a task (pure; tested). Nothing here sends anything.</summary>
public static class TaskJson
{
    public const int TitleMax = 200, NoteMax = 2000, IdMax = 300;

    /// <summary>The fields of a task answer asked for: only what is used.</summary>
    public const string Fields = "items(id,title,notes,status,due,completed,updated,deleted,hidden,parent),nextPageToken";

    /// <summary>Null for a task that cannot be read (no id, an id that is too long, no readable time): it is skipped with a log line, never allowed to stop the list.</summary>
    public static GoogleTask? TryParse(System.Text.Json.JsonElement e)
    {
        try
        {
            if (e.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            var id = e.GetProperty("id").GetString();
            if (string.IsNullOrEmpty(id) || id.Length > IdMax) return null;
            if (!e.TryGetProperty("updated", out var up) || !DateTimeOffset.TryParse(up.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var updated)) return null;
            string? Str(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            bool Flag(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
            DateTimeOffset? completedAt = DateTimeOffset.TryParse(Str("completed"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var c) ? c.ToUniversalTime() : null;
            var parent = Str("parent");
            return new GoogleTask(id, GoogleText.Clean(Str("title"), TitleMax), GoogleText.Clean(Str("notes"), NoteMax, multiline: true), ParseDue(Str("due")),
                Str("status") == "completed", completedAt, updated.ToUniversalTime(), Flag("deleted"), Flag("hidden"), parent is { Length: > 0 and <= IdMax } ? parent : null);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>The due day is the first ten characters of Google's text ("2026-12-05T00:00:00.000Z"): a date only, never moved by a time zone. A year outside 2000 to 2100 counts as none.</summary>
    public static DateOnly? ParseDue(string? text) =>
        text is { Length: >= 10 } && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is >= 2000 and <= 2100 ? d : null;

    public static string DueText(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00.000Z";

    /// <summary>
    /// The body of an insert or a patch. A patch sets every synced field (a cleared due is sent as null; a task that is open again loses its completion time), so one call brings the task to exactly
    /// these fields. A task that is done carries no "completed": Google stamps it itself.
    /// </summary>
    public static JsonObject Body(SyncFields f)
    {
        var body = new JsonObject
        {
            ["title"] = f.Title,
            ["notes"] = f.Note,
            ["due"] = f.Due is { } d ? DueText(d) : null,
            ["status"] = f.Done ? "completed" : "needsAction",
        };
        if (!f.Done) body["completed"] = null;
        return body;
    }
}

/// <summary>How an item's fields are made for Google: a chore shows its derived next due day and is never "done" (it comes back); a one-off shows its own day and state.</summary>
public static class ItemFields
{
    public static SyncFields Of(string title, string note, bool isChore, DateOnly? due, string state) =>
        new(title, note, due, !isChore && state == "done");
}

/// <summary>The wait before the next try after an error: 2^n minutes from one minute, at most one hour, with a little jitter (docs/GOOGLE-SYNC.md, section 3).</summary>
public static class Backoff
{
    public static TimeSpan After(int failures, Random? rng = null) =>
        TimeSpan.FromSeconds(Math.Min(60 * Math.Pow(2, Math.Clamp(failures - 1, 0, 6)), 3600) + (rng ?? Random.Shared).NextDouble() * 5);
}
