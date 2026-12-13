namespace Todo.Logic;

/// <summary>
/// The one question "Für wen?" of the item form (C03): Haushalt, Ich, a person, or Reihum, in one chooser. The server maps it onto the fields the services know (whose, who it is given to, the rotation);
/// a private item keeps its own values: "mine" (only me), "mine:&lt;person&gt;" (private, given to that person) and "mine-rota" (private, rotating), so saving it never makes it the household's;
/// a post without it (an older client, the AI's page) is read the old way, field by field.
/// </summary>
public readonly record struct ForWhom(bool Household, Guid? Assignee, bool Rota)
{
    public const string HouseholdValue = "household", MineValue = "mine", RotaValue = "rota", MineRotaValue = "mine-rota", MinePersonPrefix = "mine:";

    /// <summary>What the chooser posted: null when it posted nothing usable (then the old fields rule). Reihum only means something for a chore; for anything else it is the household's.</summary>
    public static ForWhom? Parse(string? chosen, bool chore)
    {
        if (string.IsNullOrEmpty(chosen)) return null;
        return chosen switch
        {
            HouseholdValue => new ForWhom(true, null, false),
            MineValue => new ForWhom(false, null, false),
            RotaValue => new ForWhom(true, null, chore),
            MineRotaValue => new ForWhom(false, null, chore),
            _ when chosen.StartsWith(MinePersonPrefix, StringComparison.Ordinal) => Guid.TryParse(chosen.AsSpan(MinePersonPrefix.Length), out var given) ? new ForWhom(false, given, false) : null,
            _ => Guid.TryParse(chosen, out var person) ? new ForWhom(true, person, false) : null,
        };
    }

    /// <summary>The value the chooser starts with for an item that exists.</summary>
    public static string Start(bool household, Guid? assignee, bool rotates) =>
        !household ? (rotates ? MineRotaValue : assignee is { } p ? MinePersonPrefix + p.ToString("D") : MineValue) : rotates ? RotaValue : assignee is { } a ? a.ToString("D") : HouseholdValue;
}
