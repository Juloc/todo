using System.Globalization;
using Base.Service;
using Base.Ui;
using Todo.Components;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// "Erledigt": everything done, one list by day, newest first, <see cref="ReadDone.Size"/> at a time (the base's <see cref="Pager"/>). The filters stand in the address as on the lists; <c>from</c> is the view the way back leads to.
/// A row is taken back in place: each is a part of its own that the answer no longer holds, so only it leaves and the rows loaded so far stay.
/// </summary>
// PERF-04: up to 50 rows, each with its tick's form
[Budget(Kb = 200)]
[Page("/done", "items.read")]
public sealed class DonePage(ReadDone read, ReadBoard board, TodoBadges badges) : Page
{
    private DoneView _view = default!;
    private Guid _me;
    private bool _canWrite;
    private string _query = "", _from = "/";
    private string? _back;
    private Guid[] _areas = [], _persons = [];
    private List<(string Name, string Value)> _parts = [];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        _me = c.Caller?.UserId ?? Guid.Empty;
        _query = (c.Query("q") ?? "").Trim();
        if (_query.Length > 100) _query = _query[..100];
        _areas = BoardPage.Ids(c.QueryAll("area"));
        _persons = BoardPage.Ids(c.QueryAll("person"));
        _from = Back.Path(c.Query("from"), "/");
        _back = c.Query("from") is null ? null : _from;
        if (_query.Length > 0) _parts.Add(("q", _query));
        foreach (var a in _areas) _parts.Add(("area", a.ToString("D")));
        foreach (var p in _persons) _parts.Add(("person", p.ToString("D")));
        if (_back is not null) _parts.Add(("from", _back));
        var result = await c.Run(read, new DoneQuery(_query.Length == 0 ? null : _query, _areas, _persons, DoneCursor.Parse(c.Query("after"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        await badges.Ensure(c, board);
    }

    public override void Define(PageBody page)
    {
        page.Title("done.title").Back(_from);
        List<FilterItem> filters = [BoardPage.AreaFilter(_view.Areas, _areas)];
        if (_view.People.Length > 1) filters.Add(BoardPage.PersonFilter(_view.People, _persons, _me));
        page.Add(new FilterBar("board.search", "/done", [.. filters])
        {
            SearchValue = _query, SearchPlaceholderKey = "board.search", Keep = _back is null ? [] : [("from", _back)], Strip = true,
        });
        if (_view.Rows.Length == 0)
        {
            page.Add(new EmptyState(Ic.CheckCircle, _query.Length + _areas.Length + _persons.Length > 0 ? "list.none" : "done.none") { Compact = true });
            return;
        }
        var here = OneList.Address("/done", _parts);
        page.Add(new Days(_view, _me, _canWrite, here));
        if (_view.Next is { } next) page.Add(new Pager(OneList.Address("/done", _parts.Append(("after", next.ToString())))) { Into = Days.Id });
    }

    /// <summary>A group per day in the markup of a day list (<c>section.day</c> with <c>.day-rows</c>), so the pager lets a day go on across two pages.</summary>
    private sealed class Days(DoneView view, Guid me, bool canWrite, string here) : IComponent
    {
        public const string Id = "done-days";

        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("tdb-days"u8); h.Set(Attr.Id, Id);
            var rows = view.Rows;
            for (var i = 0; i < rows.Length;)
            {
                var day = rows[i].Completion.DoneOn;
                h.Open(Tag.Section); h.Class("day"u8); h.Set(Attr.Data("day"), day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                h.Open(Tag.H2);
                if (day == view.Today) new T("fmt.today").Write(ref h);
                else if (day == view.Today.AddDays(-1)) new T("fmt.yesterday").Write(ref h);
                else h.Text(Bits.Day(h.Texts.Format, day, view.Today));
                h.Close(Tag.H2);
                h.Open(Tag.Div); h.Class("day-rows"u8);
                for (; i < rows.Length && rows[i].Completion.DoneOn == day; i++) Row(ref h, rows[i]);
                h.Close(Tag.Div);
                h.Close(Tag.Section);
            }
            h.Close(Tag.Div);
        }

        private void Row(ref Html h, DoneRow row)
        {
            var c = row.Completion;
            var part = "d-" + c.Id.ToString("N");
            List<TickPart> meta = new(2);
            var at = Array.FindIndex(view.Areas, a => a.Id == row.AreaId);
            if (at >= 0) meta.Add(new(view.Areas[at].Name, view.Areas[at].Icon, TickPartKind.Label, OneList.Color(view.Areas, at)));
            if (c.DoneBy is { } who && who != me) meta.Add(new(c.DoneByName ?? ""));
            // a part of its own, which may go: taken back, the row leaves and nothing else is put anew
            h.Open(Tag.Div); h.Set(Swap.PartAttr, part); h.Flag(Swap.GoneAttr);
            h.Open(Tag.Ul); h.Class("tdb-rows"u8);
            new TaskRow(OneList.Ticked(c, here, canWrite, [.. meta], "done-" + c.Id.ToString("D"), [part]), new El(Tag.Div).Class("tdb-star")).Write(ref h);
            h.Close(Tag.Ul);
            h.Close(Tag.Div);
        }
    }
}
