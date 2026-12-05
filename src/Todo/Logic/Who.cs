using Base.Core;

namespace Todo.Logic;

/// <summary>
/// Who an item is for (docs/ARCHITECTURE.md, section 3), pure: the shape of an assignment (given to one person, or a rotation of at least two, never both; a rotation needs a chore) and
/// who may be named at all. The services check the same rules against the database; the form checks them first, so a post never saves an item and then fails to give it.
/// </summary>
public static class Who
{
    /// <summary>The wrong fields of an assignment, or null: <c>rota</c> with both set, with one person only, with a repeated person, or on an item that does not come back.</summary>
    public static Error? Check(Guid? assignee, IReadOnlyList<Guid> rota, bool chore)
    {
        var v = new Validator();
        if (rota.Count > 0)
        {
            if (assignee is not null) v.Fail("rota", Validator.NotValid);
            else if (rota.Count == 1) v.Fail("rota", Validator.TooShort);
            else if (!chore) v.Fail("rota", Validator.NotValid);
            else if (rota.Distinct().Count() != rota.Count) v.Fail("rota", Validator.NotValid);
        }
        return v.Error;
    }

    /// <summary>May <paramref name="person"/> be given a private item, or be in its rotation? Only its owner and the people it is shared with (a household item: anybody).</summary>
    public static bool MayHave(Guid? owner, IReadOnlyCollection<Guid> shared, Guid person) => owner is null || owner == person || shared.Contains(person);
}
