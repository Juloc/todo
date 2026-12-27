using Base.Service;
using Base.Web;

namespace Todo.Components;

/// <summary>
/// Whether there is more than one person, from memory: the menu shows "Personen" only then (a place's check reads no database). The lists note what they read (<see cref="See"/>); until the first list is read after a start, it says no.
/// </summary>
public sealed class FamilySize
{
    private volatile bool _more;

    public void See(int people) => _more = people > 1;

    public BaseAppOptions Menu(BaseAppOptions options) => options with { Places = [.. options.Places.Select(p => p.Path == "/persons" ? p with { Check = _ => _more } : p)] };
}
