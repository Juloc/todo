using System.Text.Json;
using Base.Ui;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// The quick-add sheet (the base's <see cref="BottomSheet"/>, decision 732), opened by the page's main action <see cref="Opener"/> in the top bar, the sheet holding the plain form with one field that posts to <c>/capture</c> (PAGE-01).
/// With <c>p/QuickAdd.js</c> (Todo's own) the words the line names (#area, @label, +person, !1..!3, a day, a time, a rhythm) are marked in the field and the chips under it (day, priority, area) show and set them. A wide screen hides the bar
/// (the add row at the top of the list, <see cref="Todo.Pages.CaptureBar"/>). Write it OUTSIDE any swapped part: a sheet inside one would be replaced while open.
/// </summary>
internal sealed class QuickAdd(string next, CaptureWords words) : IComponent
{
    private static readonly Attr IconName = Attr.Data("i"), Words = Attr.Data("words"), TToday = Attr.Data("t-today"), TTomorrow = Attr.Data("t-tomorrow"), TDay = Attr.Data("t-day"), TPrio = Attr.Data("t-prio"), TArea = Attr.Data("t-area");

    private const string SheetId = "quick-add";

    /// <summary>The page's main action that opens the sheet (ENTSCHEIDUNGEN 21.12.: a page's actions sit in the top bar on a phone, never a loose button in the content): put it into the page's <see cref="ActionBar"/>.</summary>
    public static LinkButton Opener() => new(BottomSheet.Opener(SheetId), "up.add", ButtonKind.Primary) { IconName = Ic.Plus };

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
            h.AttrT(TToday, "qa.today"); h.AttrT(TTomorrow, "qa.tomorrow"); h.AttrT(TDay, "qa.day"); h.AttrT(TPrio, "qa.priority"); h.AttrT(TArea, "qa.area");
            new Form("/capture", new QuickField(), new HiddenField("next", next), new Button("capture.add", ButtonKind.Primary) { IconName = Ic.Plus, IconOnly = true }) { Id = "quick-form", Layout = "" }.Write(ref h);
            h.Open(Tag.Div); h.Class("qa-chips"u8); h.Close(Tag.Div);
            // the icons of the chips, for the script to copy (the sprite is the base's, an icon is written by Icon.Write only)
            h.Open(Tag.Div); h.Class("qa-icons"u8); h.Set(Attr.Hidden, "");
            foreach (var name in new[] { Ic.Clock, Ic.Star, "home" }) { h.Open(Tag.Span); h.Set(IconName, name); Icon.Write(ref h, name); h.Close(Tag.Span); }
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        }
    }

    /// <summary>The field: a textarea of two lines (one line makes one item; several lines, one per item, open the preview of <c>/capture</c>) (an own id, so it does not clash with the wide add row's field), the label for screen readers.</summary>
    private sealed class QuickField : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("qa-field"u8);
            h.Open(Tag.Label); h.Class("sr-only"u8); h.Set(Attr.For, "qa-text"); h.T("capture.label"); h.Close(Tag.Label);
            h.Open(Tag.Textarea); h.Class("qa-input"u8); h.Set(Attr.Id, "qa-text"); h.Set(Attr.NameOf, "text"); h.Set(Attr.Rows, "2"); h.Set(Attr.Maxlength, "4000"); h.Flag(Attr.Required);
            h.AttrT(Attr.Placeholder, "qa.placeholder"); h.Set(Attr.Autocomplete, "off");
            h.Close(Tag.Textarea);
            h.Close(Tag.Div);
        }
    }
}
