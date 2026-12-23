using Base.Service;
using Base.Ui;
using Todo.Data;
using Todo.Services;

namespace Todo.Pages;

/// <summary>
/// The widget "Due today" (SHELL-04, decision 402), a part at <c>/widgets/today</c> that the desk frames at the tile's size: small the number due today for the person and the next one, medium up to three rows with their tick, large up to six
/// and, in one line, how many more there are and how many are late (both when both apply). One service call, the same <see cref="ReadToday"/> as the page (the one visibility condition; what is another person's turn is not in the person's rows). A tick is the page's own post to
/// <c>/items/&lt;id&gt;/done</c> (the completion's id made here, <c>next</c> leading back to this widget), so it settles like a tick on Today and works without script. No colour value: only kit classes.
/// </summary>
[Part(Address, "items.read")]
public sealed class TodayWidget(ReadToday read) : Widget
{
    public const string Address = "/widgets/today";

    /// <summary>How many rows each size shows.</summary>
    public const int Wide = 3, Large = 6;

    private TodayView _view = new(default, default, [], [], 0, false, [], 0);
    private bool _canWrite;

    protected override async ValueTask LoadData(PageContext c)
    {
        _canWrite = c.Allows("items.write");
        var r = await c.Run(read, new TodayQuery(null));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    protected override IComponent Content(string size)
    {
        var open = _view.Rows.Where(r => r.Done is null).ToArray();
        // the way back after a tick asks in cells (decision 900): read as cells, the preset words 2x1 and 2x2 are the small tile
        var (w, h) = WidgetSize.Cells(size);
        return new Tile(open, size, _canWrite, $"{Address}?size={w}x{h}");
    }

    private sealed class Tile(TodayRow[] open, string size, bool canWrite, string next) : IComponent
    {
        public void Write(ref Html h)
        {
            if (open.Length == 0) { h.Open(Tag.Div); h.Class("d-big"u8); h.Open(Tag.B); h.Text("0"); h.Close(Tag.B); h.Open(Tag.Span); h.T("widget.none"); h.Close(Tag.Span); h.Close(Tag.Div); return; }
            if (size == WidgetSize.Small)
            {
                h.Open(Tag.Div); h.Class("d-big"u8);
                h.Open(Tag.B); h.Text(open.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.B);
                h.Open(Tag.Span); h.T("widget.next"); h.Text(" "); h.Text(open[0].Item.Title); h.Close(Tag.Span);
                h.Close(Tag.Div);
                return;
            }
            var take = size == WidgetSize.Large ? Large : Wide;
            h.Open(Tag.Div); h.Class("tick-rows"u8);
            for (var k = 0; k < open.Length && k < take; k++) Row(ref h, open[k]);
            h.Close(Tag.Div);
            var late = open.Count(r => r.LateDays > 0);
            var showLate = size == WidgetSize.Large && late > 0;
            var more = open.Length - take;
            if (showLate || more > 0)
            {
                // one line for both, so the large tile keeps its height
                h.Open(Tag.P); h.Class("muted small"u8);
                if (more > 0) h.Plural("widget.more", more);
                if (more > 0 && showLate) h.Text(" · ");
                if (showLate) h.Plural("widget.late", late);
                h.Close(Tag.P);
            }
        }

        private void Row(ref Html h, TodayRow r)
        {
            h.Open(Tag.Div); h.Class("tick-row"u8); if (r.LateDays > 0) h.Class("late"u8);
            (string Name, string Value)[] title = [("title", r.Item.Title)];
            if (canWrite) TickButton.Write(ref h, "/items/" + r.Item.Id.ToString("D") + "/done", false, "row.tick", null, title, [("cid", Guid.CreateVersion7().ToString("D")), ("next", next)]);
            h.Open(Tag.Div); h.Class("tick-main"u8); h.Open(Tag.Span); h.Class("tick-title"u8); h.Text(r.Item.Title); h.Close(Tag.Span); h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
    }
}
