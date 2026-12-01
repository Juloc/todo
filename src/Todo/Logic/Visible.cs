namespace Todo.Logic;

/// <summary>
/// Who sees an item (docs/ARCHITECTURE.md, section 2), in ONE place: a household item every person of the household, a private item its owner (and, from milestone 2, the people
/// it is shared with). Every read and every write of an item names it, so another person's private item is "not found" for a read and for every write by a guessed id (DATA-03:
/// a statement that writes a private item names its owner through this condition). The signed-in person is always the parameter <c>$1</c>.
/// </summary>
public static class Visible
{
    /// <summary>The condition on an item of the alias <c>i</c>.</summary>
    public const string Item = "(i.owner_id is null or i.owner_id = $1)";

    /// <summary>The condition on an area of the alias <c>a</c>: the household's areas and the person's own.</summary>
    public const string Area = "(a.owner_id is null or a.owner_id = $1)";
}
