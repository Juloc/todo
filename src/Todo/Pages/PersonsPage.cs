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
[Budget(Kb = 900, Calls = 8, Trips = 9)]
[Page("/persons", "items.read")]
public sealed class PersonsPage(ReadBoard read, ReadDone readDone, ReadItemRow readRow, ReadTidyState readTidy, TodoBadges badges, ReadAiChoice readAi, FamilySize family, LastView last) : BoardPage(read, readDone, readRow, readTidy, badges, readAi, family, last)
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
        List<TabItem> tabs = [new(TabHref(Me.ToString("D")), new AreaMark(Ic.User, 0), new T("list.me"), Open(Me), _who == Me)];
        var other = 0;
        foreach (var p in Board.People)
        {
            if (p.Id == Me) continue;
            tabs.Add(new(TabHref(p.Id.ToString("D")), new AreaMark(Ic.User, tones[other++ % tones.Length]), new Text(p.Name), Open(p.Id), _who == p.Id));
        }
        // nobody has done nothing: that tab stands among what is done only while it is the open one
        if (!Done || _who is null) tabs.Add(new(TabHref(Nobody), new AreaMark(Ic.Users, null), new T("list.nobody"), Open(Guid.Empty), _who is null));
        page.Add(new TabbedBoard("nav.persons", [.. tabs], [Shown]));
    }
}
