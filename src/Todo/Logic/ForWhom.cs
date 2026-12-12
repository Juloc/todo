namespace Todo.Logic;

/// <summary>
/// The one question "Für wen?" of the item form (C03): Haushalt, Ich, a person, or Reihum, in one chooser. The server maps it onto the fields the services know (whose, who it is given to, the rotation);
/// a post without it (an older client, the AI's page) is read the old way, field by field.
/// </summary>
public readonly record struct ForWhom(bool Household, Guid? Assignee, bool Rota)
{
    public const string HouseholdValue = "household", MineValue = "mine", RotaValue = "rota";

    /// <summary>What the chooser posted: null when it posted nothing usable (then the old fields rule). Reihum only means something for a chore; for anything else it is the household's.</summary>
    public static ForWhom? Parse(string? chosen, bool chore)
    {
        if (string.IsNullOrEmpty(chosen)) return null;
        return chosen switch
        {
            HouseholdValue => new ForWhom(true, null, false),
            MineValue => new ForWhom(false, null, false),
            RotaValue => new ForWhom(true, null, chore),
            _ => Guid.TryParse(chosen, out var person) ? new ForWhom(true, person, false) : null,
        };
    }

    /// <summary>The value the chooser starts with for an item that exists.</summary>
    public static string Start(bool household, Guid? assignee, bool rotates) =>
        !household ? MineValue : rotates ? RotaValue : assignee is { } a ? a.ToString("D") : HouseholdValue;
}
