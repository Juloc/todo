namespace Todo.Logic;

/// <summary>
/// The owner keys of the items' bin (base decision 585, <c>item.owner_key</c>, migration 015): a private item's key is its owner's id, a household item's key is <see cref="Household"/>.
/// A person may delete or restore an item whose key is one of <see cref="For"/>: their own id and the household's, never another person's (and never one that is only shared with them).
/// </summary>
public static class BinKeys
{
    /// <summary>The one key of every household item (the same constant as in migration 015; no person has this id).</summary>
    public static readonly Guid Household = new("00000000-0000-0000-0000-000000000001");

    /// <summary>The keys a person acts for: their own and the household's.</summary>
    public static Guid[] For(Guid person) => [person, Household];
}
