using System.Globalization;
using System.Text.Json;
using Base.Core;

namespace Todo.Ai;

/// <summary>
/// Reading what the AI answered, strictly and without trust (docs/ARCHITECTURE.md, section 13): the answer must be one small JSON object (a fence of three backticks around it is taken off, nothing else is forgiven), it is nesting-limited and
/// size-limited, every member has its type and range, a text has no control character, a name of an area counts only when it is one the person may use, and a day only when it is a real day not before today. Whatever does not fit is
/// <c>ai_bad_answer</c> (the person sees a short message and can try again); nothing of a wrong answer reaches a row. The text of a title stays text: the pages write it escaped (SEC-05).
/// </summary>
public static class AiAnswers
{
    public const string BadAnswer = "ai_bad_answer";
    public const int MaxChars = 8000, MaxTidyChars = 32_000, MaxSteps = 12, MaxHint = 160, MaxReason = 40;

    public static Error Bad() => new(ErrorKind.BadGateway, BadAnswer, "The AI's answer could not be used.");

    private static readonly string[] DayNames = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    /// <summary>The answer as one JSON object, or null when it is none.</summary>
    public static JsonElement? Object(string? answer, int maxChars = MaxChars)
    {
        if (answer is null) return null;
        var text = answer.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var nl = text.IndexOf('\n');
            if (nl < 0 || !text.EndsWith("```", StringComparison.Ordinal)) return null;
            text = text[(nl + 1)..^3].Trim();
        }
        if (text.Length == 0 || text.Length > maxChars || text[0] != '{') return null;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 6, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A clean one-line text of 1 to <paramref name="max"/> characters, or null: no control character, no line break, no edge space.</summary>
    public static string? Line(JsonElement e, int max)
    {
        if (e.ValueKind != JsonValueKind.String) return null;
        var s = e.GetString()!.Trim();
        if (s.Length == 0 || s.Length > max) return null;
        foreach (var ch in s) if (char.IsControl(ch)) return null;
        return s;
    }

    /// <summary>A whole number in the range, or null (a decimal, a string and a number out of range are none).</summary>
    public static int? Whole(JsonElement e, int min, int max) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n) && n >= min && n <= max ? n : null;

    private static bool Has(JsonElement o, string name, out JsonElement value) => o.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;

    /// <summary>The proposal for one sentence. <paramref name="areas"/> are the areas the person may use; <paramref name="today"/> the person's day.</summary>
    public static Result<ItemProposal> Item(string? answer, IReadOnlyList<AiArea> areas, DateOnly today)
    {
        if (Object(answer) is not { } o) return Bad();
        if (!o.TryGetProperty("title", out var t) || Line(t, 200) is not { } title) return Bad();
        Guid? area = null;
        if (Has(o, "area", out var a))
        {
            if (a.ValueKind != JsonValueKind.String) return Bad();
            foreach (var x in areas) if (string.Equals(x.Name, a.GetString()?.Trim(), StringComparison.OrdinalIgnoreCase)) { area = x.Id; break; }          // a name that is none of the person's areas is no area
        }
        int? minutes = null;
        if (Has(o, "minutes", out var m)) { minutes = Whole(m, 1, 600); if (minutes is null) return Bad(); }
        if (!o.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) return Bad();
        switch (k.GetString())
        {
            case "task":
                DateOnly? due = null;
                if (Has(o, "due", out var d))
                {
                    if (d.ValueKind != JsonValueKind.String || !DateOnly.TryParseExact(d.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day < today || day > today.AddYears(5)) return Bad();
                    due = day;
                }
                return new ItemProposal(title, area, minutes, "once", 1, "day", 0, due);
            case "chore":
                if (!Has(o, "rhythm", out var r) || r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return Bad();
                var kind = type.GetString();
                if (kind is not ("after" or "every" or "weekdays")) return Bad();
                var n = 1;
                if (Has(r, "n", out var nn)) { if (Whole(nn, 1, 365) is not { } got) return Bad(); n = got; }
                else if (kind != "weekdays") return Bad();
                var unit = "week";
                if (kind != "weekdays")
                {
                    if (!r.TryGetProperty("unit", out var u) || u.ValueKind != JsonValueKind.String || u.GetString() is not ("day" or "week" or "month")) return Bad();
                    unit = u.GetString()!;
                }
                var days = 0;
                if (kind == "weekdays")
                {
                    if (!r.TryGetProperty("days", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is 0 or > 7) return Bad();
                    foreach (var one in list.EnumerateArray())
                    {
                        var at = one.ValueKind == JsonValueKind.String ? Array.IndexOf(DayNames, one.GetString()) : -1;
                        if (at < 0) return Bad();
                        days |= 1 << at;
                    }
                }
                return new ItemProposal(title, area, minutes, kind, n, unit, days, null);
            default: return Bad();
        }
    }

    /// <summary>The steps proposed for an item: 1 to <see cref="MaxSteps"/>, each with a clean title and a size or none.</summary>
    public static Result<StepProposal[]> Steps(string? answer)
    {
        if (Object(answer) is not { } o || !o.TryGetProperty("steps", out var list) || list.ValueKind != JsonValueKind.Array) return Bad();
        var n = list.GetArrayLength();
        if (n is 0 or > MaxSteps) return Bad();
        var steps = new List<StepProposal>(n);
        foreach (var s in list.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("title", out var t) || Line(t, 200) is not { } title) return Bad();
            int? minutes = null;
            if (Has(s, "minutes", out var m)) { minutes = Whole(m, 1, 600); if (minutes is null) return Bad(); }
            steps.Add(new StepProposal(title, minutes));
        }
        return steps.ToArray();
    }

    /// <summary>The area and the size proposed for an item. Either is null when the AI gave none (or an area that is none of the person's); an answer with a wrong type is bad.</summary>
    public static Result<(Guid? Area, int? Minutes)> Fill(string? answer, IReadOnlyList<AiArea> areas)
    {
        if (Object(answer) is not { } o) return Bad();
        Guid? area = null;
        if (Has(o, "area", out var a))
        {
            if (a.ValueKind != JsonValueKind.String) return Bad();
            foreach (var x in areas) if (string.Equals(x.Name, a.GetString()?.Trim(), StringComparison.OrdinalIgnoreCase)) { area = x.Id; break; }
        }
        int? minutes = null;
        if (Has(o, "minutes", out var m)) { minutes = Whole(m, 1, 600); if (minutes is null) return Bad(); }
        return (area, minutes);
    }

    private static readonly string[] TidyWords = ["today", "monday", "noday", "done"];

    /// <summary>What the answer says about one item; the last three only when it says them (whether they change anything is the caller's to decide).</summary>
    public readonly record struct TidyAnswer(string What, string Reason, string? Title = null, string? Repeat = null, string? List = null);

    /// <summary>
    /// What is proposed for the items of one batch, by the number the prompt gave each (<paramref name="repeats"/> says which of them repeat). One answer per item: a number that was not asked is dropped (the first of a number wins), a missing
    /// one, an unknown word and "noday" for a repeating one are "unsure". A reason is one line of plain text, cut to <see cref="MaxReason"/> characters. A title or list that is no clean line, and a repeat that is none of <see cref="Todo.Services.FactInput.Repeats"/> (or "once"), is left out.
    /// </summary>
    public static Result<TidyAnswer[]> Tidy(string? answer, IReadOnlyList<bool> repeats)
    {
        if (Object(answer, MaxTidyChars) is not { } o || !o.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array) return Bad();
        var got = new TidyAnswer?[repeats.Count];
        foreach (var x in list.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty("n", out var number) || Whole(number, 1, repeats.Count) is not { } n || got[n - 1] is not null) continue;
            var what = x.TryGetProperty("do", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : "";
            var unfit = what == "noday" && repeats[n - 1];
            // the reason of a choice that was refused would speak for it, so it goes too
            var repeat = x.TryGetProperty("repeat", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            got[n - 1] = new(TidyWords.Contains(what) && !unfit ? what : "unsure", !unfit && x.TryGetProperty("why", out var why) ? Reason(why) : "",
                x.TryGetProperty("title", out var t) ? Line(t, 200) : null,
                repeat != "once" && Todo.Services.FactInput.Repeats.Contains(repeat) ? repeat : null,
                x.TryGetProperty("list", out var l) ? Line(l, 60) : null);
        }
        return got.Select(g => g ?? new("unsure", "")).ToArray();
    }

    private static string Reason(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.String) return "";
        var clean = string.Join(' ', new string([.. e.GetString()!.Select(c => char.IsControl(c) || char.IsSeparator(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length <= MaxReason) return clean;
        return clean[..(char.IsHighSurrogate(clean[MaxReason - 1]) ? MaxReason - 1 : MaxReason)].TrimEnd();
    }

    /// <summary>
    /// The hints of the weekly card by the number the prompt gave each entry. A hint that is not clean is left out (its entry shows without one), an id that was not asked about is ignored, the first hint of an id wins. A bad answer as a whole is bad.
    /// </summary>
    public static Result<Dictionary<int, string>> Hints(string? answer, int count)
    {
        if (Object(answer) is not { } o || !o.TryGetProperty("hints", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 50) return Bad();
        var hints = new Dictionary<int, string>();
        foreach (var h in list.EnumerateArray())
        {
            if (h.ValueKind != JsonValueKind.Object || !h.TryGetProperty("id", out var id) || Whole(id, 1, count) is not { } n || hints.ContainsKey(n)) continue;
            if (h.TryGetProperty("hint", out var text) && Line(text, MaxHint) is { } line) hints[n] = line;
        }
        return hints;
    }
}
