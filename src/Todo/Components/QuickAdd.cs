using System.Text.Json;
using Base.Ui;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The quick-add sheet (the base's <see cref="BottomSheet"/>, decision 732), opened by the page's main action <see cref="Opener"/> in the top bar, the sheet holding the plain form with one line that posts to <c>/capture</c> (PAGE-01), the small AI key beside it, the day and time under it and the one big key "Create" at its foot.
/// With <c>p/QuickAdd.js</c> (Todo's own) the words the line names (#area, @label, +person, !1..!3, a day, a time, a rhythm) are marked in the field, and the day and time read fill the base's <see cref="WhenPick"/>. Write it OUTSIDE any swapped part: a sheet inside one would be replaced while open.
/// </summary>
internal sealed class QuickAdd(string next, CaptureWords words, IComponent? ai = null) : IComponent
{
    private static readonly Attr Words = Attr.Data("words");

    private const string SheetId = "quick-add";
    internal const string FormId = "quick-form";

    /// <summary>The page's main action that opens the sheet (a page's actions sit in the top bar, never a loose button in the content): put it into the page's <see cref="ActionBar"/>.</summary>
    public static LinkButton Opener() => new(BottomSheet.Opener(SheetId), "board.new", ButtonKind.Primary) { IconName = Ic.Plus };

    public void Write(ref Html h)
    {
        new BottomSheet(SheetId, "board.new", new Body(next, words, ai)).Write(ref h);
        h.Use("p/QuickAdd.js");
    }

    /// <summary>What stands in the sheet: the form and the data the script reads (the words of the person).</summary>
    private sealed class Body(string next, CaptureWords words, IComponent? ai) : IComponent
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
            // the base's marked field, one line that grows (one line makes one item, several lines, one per item, open the preview of /capture)
            new Form("/capture", new MarkedField("text", "capture.label") { Id = "qa-text", Grows = true, Send = ai, PlaceholderKey = "qa.placeholder", MaxLength = 4000, Required = true }, new WhenPick { Id = "qa-when" },
                new Button("qa.create", ButtonKind.Primary) { IconName = Ic.Plus, Wide = true },
                new HiddenField("area", ""), new HiddenField("person", ""), new HiddenField("colday", ""), new HiddenField("household", ""), new HiddenField("noday", ""), new HiddenField("notime", ""), new HiddenField("next", next)) { Id = FormId }.Write(ref h);
            h.Close(Tag.Div);
        }
    }
}
