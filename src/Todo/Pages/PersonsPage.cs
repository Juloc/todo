using Base.Service;
using Base.Ui;
using Todo.Ai;
using Todo.Components;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// "Personen" of the navigation: a tab for the reader, one for every other person and "Niemand"; under it the columns of the days with the tasks that are for that person (given to them, their turn, or their own). Only what the reader may see
/// is counted and shown. <c>/people</c> is the base's page of the accounts, so this has its own address.
/// </summary>
[Budget(Kb = 900, Calls = 9, Trips = 12)]
[Page("/persons", "items.read")]
public sealed class PersonsPage(ReadBoard read, ReadDone readDone, ReadItemRow readRow, ReadTidyState readTidy, TodoBadges badges, ReadAiChoice readAi, FamilySize family, LastView last, ReadRoutineAsks readAsks) : BoardPage(read, readDone, readRow, readTidy, badges, readAi, family, last, readAsks)
{
    private const string Nobody = "none";

    private Guid? _who;
    private string? _lastUsed;

    private protected override async ValueTask Prepare(PageContext c, LastView last, bool phone)
    {
        if (Tab is null) _lastUsed = await last.Person(c, phone);
    }

    private protected override string Path => "/persons";

    private protected override string TitleKey => "nav.persons";

    private protected override OneList Make()
    {
        // the tab of the address, else the one used last, else the first with something in it
        var t = Tab ?? _lastUsed ?? First();
        _who = t == Nobody ? null : Guid.TryParse(t, out var id) && Board.People.Any(p => p.Id == id) ? id : Me;
        Tab = _who?.ToString("D") ?? Nobody;
        return Start(r => r.ForId == _who, hidePerson: true, tab: Tab);
    }

    private string First()
    {
        var busy = Board.Rows.Select(r => r.ForId ?? Guid.Empty).ToHashSet();
        foreach (var id in Board.People.OrderByDescending(p => p.Id == Me).Select(p => p.Id))
            if (busy.Contains(id)) return id.ToString("D");
        return busy.Contains(Guid.Empty) ? Nobody : Me.ToString("D");
    }

    /// <summary>A person's tab of what is done holds what that person did.</summary>
    private protected override DoneQuery AskDone() => base.AskDone() with { People = [_who ?? Guid.Empty] };

    private protected override void Body(PageBody page)
    {
        var open = List.Filter().ToLookup(r => r.ForId ?? Guid.Empty);
        ReadOnlySpan<int> tones = [1, 3, 6, 5, 4, 2, 8, 7, 9];
        int? Open(Guid who) => Done ? null : open[who].Count();
        List<NavLink> tabs = [new(TabHref(Me.ToString("D")), "list.me", _who == Me) { Mark = new CatMark(Ic.User, 0), Count = Open(Me) }];
        var other = 0;
        foreach (var p in Board.People)
        {
            if (p.Id == Me) continue;
            tabs.Add(new(TabHref(p.Id.ToString("D")), "", _who == p.Id) { Mark = new CatMark(Ic.User, tones[other++ % tones.Length]), Text = p.Name, Count = Open(p.Id) });
        }
        // nobody has done nothing: that tab stands among what is done only while it is the open one
        if (!Done || _who is null) tabs.Add(new(TabHref(Nobody), "list.nobody", _who is null) { Mark = new CatMark(Ic.Users), Count = Open(Guid.Empty) });
        page.Add(new TabPanel(new Tabs("nav.persons", [.. tabs]), Shown) { Name = "board", Fill = true });
    }
}
