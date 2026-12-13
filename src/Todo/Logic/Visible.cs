namespace Todo.Logic;

/// <summary>
/// Who sees an item (docs/ARCHITECTURE.md, section 2), in ONE place: a household item every person of the household, a private item its owner and the people it is shared
/// with (<c>item_share</c>). A child (a line of a checklist, a step of a project) is seen exactly by who sees its PARENT, never by its own owner column or shares, so a guessed id of a child of another person's
/// private item is "not found" too (docs/ARCHITECTURE.md, section 2). Every read and every write of an item names it, so another person's private item is "not found" for a read and for every write by a guessed id (DATA-03:
/// a statement that writes a private item names its owner through this condition). The signed-in person is always the parameter <c>$1</c>.
/// </summary>
public static class Visible
{
    /// <summary>The condition on an item of the alias <c>i</c>.</summary>
    public const string Item = "(i.deleted_at is null and " + ItemInBin + ")";

    /// <summary>
    /// The same visibility, but of an item that may be in the bin (<c>deleted_at</c> set): only <see cref="Items"/>'s restore restores with it (a person restores what they could see; the household's and their own, as they deleted it). A child of an item in the bin
    /// is not visible either (its parent is not).
    /// </summary>
    public const string ItemInBin =
        "(case when i.parent_id is null then (i.owner_id is null or i.owner_id = $1 or exists (select 1 from item_share s where s.item_id = i.id and s.user_id = $1)) "
        + "else exists (select 1 from item pv where pv.id = i.parent_id and pv.deleted_at is null and (pv.owner_id is null or pv.owner_id = $1 or exists (select 1 from item_share s where s.item_id = pv.id and s.user_id = $1))) end)";

    /// <summary>
    /// The same condition for the person that a column names (<c>pp.id</c>) instead of <c>$1</c>: for a statement that reads for several people at once (the door of calendar, one statement for every person who plans with it).
    /// It is the one fragment above with the person replaced, never a second rule.
    /// </summary>
    public static string ItemFor(string person) => Item.Replace("$1", person, StringComparison.Ordinal);

    /// <summary>
    /// Added to <see cref="Item"/> for a write that only the owner of a private item (or any adult, for a household item) may make, such as a change of its area (docs/DECISIONS.md, 2026-12-04): a person a private item is
    /// only SHARED with may see and edit it, but not do this. The same rule as <c>keep</c> in <c>SaveItem</c>.
    /// </summary>
    public const string ItemMayChangeArea = "(i.owner_id is null or i.owner_id = $1)";

    /// <summary>The condition on an area of the alias <c>a</c>: the household's areas and the person's own.</summary>
    public const string Area = "(a.owner_id is null or a.owner_id = $1)";

    /// <summary>The condition on a label of the alias <c>l</c>: the household's labels and the person's own (another person's private label never shows, on any item).</summary>
    public const string Label = "(l.owner_id is null or l.owner_id = $1)";

    /// <summary>
    /// Who may remove an item of the alias <c>i</c> (the bin's rule, the owner key of <see cref="BinKeys"/>): the household's items and the person's own, never one that is only shared with them. Used together with <see cref="Item"/>, never instead of it.
    /// The weekly card's "Archive" uses it for its candidates and for the act itself.
    /// </summary>
    public const string ItemRemovable = "(i.owner_id is null or i.owner_id = $1)";
}
