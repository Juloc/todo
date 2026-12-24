namespace Todo.Ai;

/// <summary>What the AI features need to know about a person: whether the AI can be used at all (a hub is set up and the person switched it on, in the base's card) and the person's two switches of todo.</summary>
public sealed record AiChoice(bool Available, bool Suggest, bool Weekly, bool Configured);

/// <param name="Suggest">An area and a size are proposed for a new item that has none.</param>
/// <param name="Weekly">The weekly card is made and shown.</param>
public sealed record AiChoiceInput(bool Suggest, bool Weekly);

/// <summary>An area a proposal may name (the household's, or the person's own).</summary>
public sealed record AiArea(Guid Id, string Name, string Icon, bool Household);

/// <summary>
/// What the AI proposed for one sentence, after it was read strictly (<see cref="AiAnswers.Item"/>): the person confirms or edits it, nothing is saved before. <see cref="Comes"/> is "once" for a task, else "after", "every" or "weekdays".
/// </summary>
public sealed record ItemProposal(string Title, Guid? AreaId, int? Minutes, string Comes, int N, string Unit, int Days, DateOnly? DueOn);

/// <summary>A proposal for a sentence, with the areas the form chooses from.</summary>
public sealed record ItemSuggestion(ItemProposal Proposal, AiArea[] Areas);

public sealed record SentenceInput(string Text);

/// <summary>One proposed step: a title and, when the AI gave one, its size in minutes.</summary>
public sealed record StepProposal(string Title, int? Minutes);

/// <summary>The steps proposed for an item, in order.</summary>
public sealed record StepsSuggestion(Guid Item, string Title, StepProposal[] Steps);

/// <summary>The area and the size proposed for an item that has none of them (either may be null: the AI had nothing to say).</summary>
public sealed record FillSuggestion(Guid Item, string Title, Guid? AreaId, int? Minutes, bool NeedsArea, bool NeedsMinutes, AiArea[] Areas);

/// <summary>The steps the person kept (and may have edited) in the proposal, to be taken over as the steps of the item.</summary>
public sealed record TakeStepsInput(Guid Item, StepProposal[] Steps);

/// <summary>The area and size the person confirmed: only what the item still lacks is written.</summary>
public sealed record ApplyFillInput(Guid Item, Guid? AreaId, int? Minutes);

/// <summary>One line of the weekly card. <see cref="Reason"/> is "late" (due long ago) or "lying" (open for weeks, untouched); <see cref="Days"/> says how long; <see cref="Hint"/> is the AI's sentence (may be null).</summary>
public sealed record WeekEntry(Guid Id, Guid ItemId, string Title, string Reason, int Days, string? Hint, string State, bool Chore);

/// <summary>What Today needs of the AI: whether to show its entry points, and this week's card (null when there is none, or the person switched it off).</summary>
public sealed record AiToday(bool Available, WeekEntry[]? Card, bool Configured);

/// <param name="Act">"today", "later", "drop" or "restore".</param>
public sealed record WeekActInput(Guid Entry, string Act)
{
    public static readonly string[] Acts = ["today", "later", "drop", "restore"];
}

/// <summary>One overdue item as the AI is shown it for "Aufräumen": only these (<see cref="AiPrompts.TidyText"/>).</summary>
public sealed record TidyLine(string Title, DateOnly Day, string? Area, string[] Labels, bool Repeats);

/// <param name="Run">The run of the window (<see cref="Todo.Services.ApplyTidy"/>): a proposal is kept for the person and this run.</param>
/// <param name="Ask">Ask the AI now; false only reads what is kept.</param>
/// <param name="Language">The language of the reasons ("de" or "en").</param>
public sealed record TidyProposalInput(Guid Run, bool Ask, string Language);

/// <param name="What">"today", "monday", "noday", "done" or "unsure".</param>
/// <param name="Reason">The AI's few words, or empty.</param>
public sealed record TidyProposed(Guid Item, string What, string Reason);

/// <param name="Items">Null when nothing was asked in this run, or what was asked is forgotten.</param>
public sealed record TidyProposal(TidyProposed[]? Items);
