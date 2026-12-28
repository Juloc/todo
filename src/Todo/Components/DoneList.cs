using System.Globalization;
using Base.Ui;
using Todo.Data;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// What is done (the filter "Status", <c>?show=done</c>): one list by day, newest first, <see cref="ReadDone.Size"/> at a time (the base's <see cref="Pager"/>), in the place of the open tasks of the same page.
/// A row is taken back in place: each is a part of its own that the answer no longer holds, so only it leaves and the rows loaded so far stay.
/// </summary>
/// <param name="here">The address of the view, without the pager's cursor.</param>
/// <param name="filtered">A filter, a search or a tab is on: an empty list says "nothing found", else "nothing done yet".</param>
internal sealed class DoneList(DoneView view, Guid me, bool canWrite, string here, bool filtered) : IComponent
{
    private const string Id = "done-days";

    /// <summary>A tab says the area or the person already, so the rows do not (as <see cref="OneList"/>).</summary>
    public bool HideArea { get; init; }

    public bool HidePerson { get; init; }

    public void Write(ref Html h)
    {
        h.Use("p/Board.js");
        if (view.Rows.Length == 0)
        {
            new EmptyState(Ic.CheckCircle, filtered ? "list.none" : "done.none") { Compact = true }.Write(ref h);
            return;
        }
        h.Open(Tag.Div); h.Class("tdb-tray"u8);
        // a group per day in the markup of a day list (section.day with .day-rows), so the pager lets a day go on across two pages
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
        if (view.Next is { } next) new Pager(here + "&after=" + Uri.EscapeDataString(next.ToString())) { Into = Id }.Write(ref h);
        h.Close(Tag.Div);
    }

    private void Row(ref Html h, DoneRow row)
    {
        var c = row.Completion;
        var part = "d-" + c.Id.ToString("N");
        List<TickPart> meta = new(2);
        var at = Array.FindIndex(view.Areas, a => a.Id == row.AreaId);
        if (at >= 0 && !HideArea) meta.Add(new(view.Areas[at].Name, view.Areas[at].Icon, TickPartKind.Label, OneList.Color(view.Areas, at)));
        if (!HidePerson && c.DoneBy is { } who && who != me) meta.Add(new(c.DoneByName ?? ""));
        // a part of its own, which may go: taken back, the row leaves and nothing else is put anew
        h.Open(Tag.Div); h.Set(Swap.PartAttr, part); h.Flag(Swap.GoneAttr);
        h.Open(Tag.Ul); h.Class("tdb-rows"u8);
        // a press on the filled tick takes the completion back, one on the title opens the task
        var cell = new TickCell(c.ItemTitle, "/items/" + c.ItemId.ToString("D") + "/window?from=" + Uri.EscapeDataString(here), "/items/" + c.ItemId.ToString("D") + "/done", "row.tick")
        {
            Done = true,
            DoneAction = "/completions/" + c.Id.ToString("D") + "/remove",
            DoneLabelKey = "row.untick",
            Fields = [("next", here)],
            Meta = [.. meta],
            AnchorId = "done-" + c.Id.ToString("D"),
            SwapParts = [part],
            Mark = canWrite ? null : Ic.CheckCircle,
            Dialog = true,
        };
        new TaskRow(cell, new El(Tag.Div).Class("tdb-star")).Write(ref h);
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }
}
