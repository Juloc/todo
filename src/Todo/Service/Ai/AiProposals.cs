using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Todo.Logic;
using Todo.Services;

namespace Todo.Ai;

/// <summary>What the three proposals read before they ask: the areas the person may use, and one item they see.</summary>
internal static class AiRead
{
    public static async Task<AiArea[]> AreasAsync(SqlScope scope, Guid user, CancellationToken ct) =>
        [.. await scope.QueryAsync($"select a.id, a.name, a.icon, a.owner_id is null from area a where {Visible.Area} order by a.owner_id is not null, lower(a.name), a.id",
            r => new AiArea(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)), ct, user)];

    /// <summary>An open top item the person sees (404 otherwise: another person's private item is never read here), with the columns the proposals need.</summary>
    public static async Task<ItemFacts?> ItemAsync(SqlScope scope, Guid user, Guid id, CancellationToken ct)
    {
        var rows = await scope.QueryAsync($"select i.title, i.note, i.minutes, i.area_id, i.owner_id, i.rule_kind is not null, i.holds from item i where {Visible.Item} and i.parent_id is null and i.state = 'open' and i.id = $2",
            r => new ItemFacts(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt16(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetBoolean(5), r.IsDBNull(6) ? null : r.GetString(6)), ct, user, id);
        return rows.Count == 0 ? null : rows[0];
    }
}

internal sealed record ItemFacts(string Title, string Note, int? Minutes, Guid? AreaId, Guid? Owner, bool Chore, string? Holds);

/// <summary>
/// One sentence becomes a proposal for an item (docs/ARCHITECTURE.md, section 13): the areas the person may use and their day go to the AI with the sentence, the answer is read strictly (<see cref="AiAnswers.Item"/>), and what comes back is a PROPOSAL.
/// Nothing is saved here; the person confirms or edits it on the page, and the saving is <see cref="SaveItem"/>. Execute: it calls the hub, outside any transaction.
/// </summary>
[NoTool("the AI proposes to a person on a page, not through a tool")]
public sealed class ProposeItem(NpgsqlDataSource db, IAiClient ai, Zones zones, TimeProvider time) : Service<SentenceInput, ItemSuggestion>
{
    public override ServiceInfo Info => new(Op.Execute, "items.write");

    protected override Error? Validate(SentenceInput input)
    {
        var v = new Validator();
        v.Text("text", input.Text, 400);
        return v.Error;
    }

    protected override async ValueTask<Result<ItemSuggestion>> Run(Call<SentenceInput> c)
    {
        AiArea[] areas;
        await using (var scope = new SqlScope(db)) areas = await AiRead.AreasAsync(scope, c.UserId, c.Ct);
        var today = Days.Today(zones, c.Caller, time);
        var answer = await ai.AskAsync(c.UserId, AiPrompts.ItemPurpose, AiPrompts.ItemSystem, AiPrompts.ItemText(c.In.Text.Trim(), areas.Select(a => a.Name), today), 600, c.Ct);
        if (!answer.Ok) return answer.Error!;
        var proposal = AiAnswers.Item(answer.Value, areas, today);
        return proposal.Ok ? new ItemSuggestion(proposal.Value, areas) : proposal.Error!;
    }
}

/// <summary>
/// Steps for one item: only that item's title, note and size go to the AI (the item must be one the person sees, a task or a project that is open; a chore or a checklist is invalid). The answer is 1 to 12 steps, read strictly.
/// A proposal, nothing saved: <see cref="TakeOverSteps"/> saves what the person kept.
/// </summary>
[NoTool("the AI proposes to a person on a page, not through a tool")]
public sealed class ProposeSteps(NpgsqlDataSource db, IAiClient ai) : Service<Guid, StepsSuggestion>
{
    public override ServiceInfo Info => new(Op.Execute, "items.write");

    protected override async ValueTask<Result<StepsSuggestion>> Run(Call<Guid> c)
    {
        ItemFacts? item;
        await using (var scope = new SqlScope(db)) item = await AiRead.ItemAsync(scope, c.UserId, c.In, c.Ct);
        if (item is null) return Error.NotFound();
        if (item.Chore || item.Holds == "checklist") return new Error(ErrorKind.Invalid, "invalid", "Only a task or a project is split into steps.", new Dictionary<string, string> { ["holds"] = Validator.NotValid });
        var answer = await ai.AskAsync(c.UserId, AiPrompts.StepsPurpose, AiPrompts.StepsSystem, AiPrompts.StepsText(item.Title, item.Note, item.Minutes), 900, c.Ct);
        if (!answer.Ok) return answer.Error!;
        var steps = AiAnswers.Steps(answer.Value);
        return steps.Ok ? new StepsSuggestion(c.In, item.Title, steps.Value) : steps.Error!;
    }
}

/// <summary>An area and a size for an item that has none (<see cref="AiPrompts.FillSystem"/>). Only what the item lacks is asked and proposed; an item that lacks nothing is a conflict. Nothing is saved: <see cref="ApplyFill"/> does that after the person said yes.</summary>
[NoTool("the AI proposes to a person on a page, not through a tool")]
public sealed class ProposeFill(NpgsqlDataSource db, IAiClient ai) : Service<Guid, FillSuggestion>
{
    public override ServiceInfo Info => new(Op.Execute, "items.write");

    protected override async ValueTask<Result<FillSuggestion>> Run(Call<Guid> c)
    {
        ItemFacts? item;
        AiArea[] areas;
        await using (var scope = new SqlScope(db))
        {
            item = await AiRead.ItemAsync(scope, c.UserId, c.In, c.Ct);
            areas = await AiRead.AreasAsync(scope, c.UserId, c.Ct);
        }
        if (item is null) return Error.NotFound();
        // another person's private item that is only shared with the caller: its area is the owner's to choose
        var needsArea = item.AreaId is null && (item.Owner is null || item.Owner == c.UserId);
        var needsMinutes = item.Minutes is null;
        if (!needsArea && !needsMinutes) return Error.Conflict("ai.nothing_to_fill", "The item has an area and a size already.");
        // a household item only sits in a household area
        var usable = item.Owner is null ? areas.Where(a => a.Household).ToArray() : areas;
        var answer = await ai.AskAsync(c.UserId, AiPrompts.FillPurpose, AiPrompts.FillSystem, AiPrompts.FillText(item.Title, item.Note, usable.Select(a => a.Name)), 300, c.Ct);
        if (!answer.Ok) return answer.Error!;
        var fill = AiAnswers.Fill(answer.Value, usable);
        if (!fill.Ok) return fill.Error!;
        return new FillSuggestion(c.In, item.Title, needsArea ? fill.Value.Area : null, needsMinutes ? fill.Value.Minutes : null, needsArea, needsMinutes, usable);
    }
}
