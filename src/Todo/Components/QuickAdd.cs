using System.Text.Json;
using Base.Ui;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The quick-add sheet (the base's <see cref="BottomSheet"/>, decision 732), opened by the page's main action <see cref="Opener"/> in the top bar, the sheet holding the plain form with one field that posts to <c>/capture</c> (PAGE-01).
/// With <c>p/QuickAdd.js</c> (Todo's own) the words the line names (#area, @label, +person, !1..!3, a day, a time, a rhythm) are marked in the field, the chips under it (priority, area) show and set them, and the day and time read fill the base's <see cref="WhenPick"/>. Write it OUTSIDE any swapped part: a sheet inside one would be replaced while open.
/// </summary>
internal sealed class QuickAdd(string next, CaptureWords words) : IComponent
{
    private static readonly Attr IconName = Attr.Data("i"), Words = Attr.Data("words"), TPrio = Attr.Data("t-prio"), TArea = Attr.Data("t-area");

    private const string SheetId = "quick-add";

    /// <summary>The page's main action that opens the sheet (a page's actions sit in the top bar, never a loose button in the content): put it into the page's <see cref="ActionBar"/>.</summary>
    public static LinkButton Opener() => new(BottomSheet.Opener(SheetId), "board.new", ButtonKind.Primary) { IconName = Ic.Plus };

    /// <summary>The full form of a new item (a checklist, a project, a chore), a quiet link under the sheet's form.</summary>
    private static LinkButton FullForm() => new("/items/new", "items.new_full", ButtonKind.Quiet) { IconName = Ic.FilePlus, Dialog = true };

    public void Write(ref Html h)
    {
        new BottomSheet(SheetId, "up.add", new Body(next, words)).Write(ref h);
        h.Use("p/QuickAdd.js");
    }

    /// <summary>What stands in the sheet: the form, the chips the script fills and the data the script reads (the words of the person, the texts, the icons of the chips).</summary>
    private sealed class Body(string next, CaptureWords words) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("qa-data"u8);
            h.Set(Words, JsonSerializer.Serialize(new
            {
                a = words.Areas.Select(x => new { n = x.Name, h = x.Household }),
                l = words.Labels.Select(x => x.Name),
                p = words.People.Select(x => x.Name),
            }));
            h.AttrT(TPrio, "qa.priority"); h.AttrT(TArea, "qa.area");
            // the base's marked field (two lines and more; one line makes one item, several lines, one per item, open the preview of /capture) with the chip row QuickAdd.js fills
            new Form("/capture", new MarkedField("text", "capture.label") { Id = "qa-text", Rows = 3, PlaceholderKey = "qa.placeholder", MaxLength = 4000, Required = true, Chips = true }, new WhenPick { Id = "qa-when" },
                new HiddenField("area", ""), new HiddenField("person", ""), new HiddenField("colday", ""), new HiddenField("household", ""), new HiddenField("noday", ""), new HiddenField("notime", ""), new HiddenField("next", next), new Button("capture.add", ButtonKind.Primary) { IconName = Ic.Plus }) { Id = "quick-form" }.Write(ref h);
            new El(Tag.P, FullForm()).Write(ref h);
            // the icons of the chips, for the script to copy (the sprite is the base's, an icon is written by Icon.Write only)
            h.Open(Tag.Div); h.Class("qa-icons"u8); h.Set(Attr.Hidden, "");
            foreach (var name in new[] { Ic.Star, "home" }) { h.Open(Tag.Span); h.Set(IconName, name); Icon.Write(ref h, name); h.Close(Tag.Span); }
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
    }
}
