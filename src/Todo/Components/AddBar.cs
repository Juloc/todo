using System.Text.Json;
using Base.Ui;
using Todo.Logic;
using Todo.Services;

namespace Todo.Components;

/// <summary>
/// "Aufgabe hinzufügen" above the base's pill on a phone (v3 ".addbar") and the quick-add sheet it opens (v3 ".qa", the template "p-add"): the bar is a link to <c>#quick-add</c>, the sheet shows by <c>:target</c> (app.css), so WITHOUT
/// script it is a plain form with one field that posts to <c>/capture</c> (PAGE-01). With <c>p/QuickAdd.js</c> the words the line names (#area, @label, +person, !1..!3, a day, a time, a rhythm) are marked in the field and the chips under it
/// (day, priority, area) show and set them. A wide screen hides both (the add row at the top of the list, <see cref="Todo.Pages.CaptureBar"/>). Fixed above the pill by app.css, which also keeps room under the list for it.
/// </summary>
// stopgap for base: a bottom sheet over a page (a link that opens it by :target, a scrim, a card that rises from the bottom edge); base has none (CODE-07)
internal sealed class AddBar(string next, CaptureWords words) : IComponent
{
    private static readonly Attr IconName = Attr.Data("i"), Words = Attr.Data("words"), TToday = Attr.Data("t-today"), TTomorrow = Attr.Data("t-tomorrow"), TDay = Attr.Data("t-day"), TPrio = Attr.Data("t-prio"), TArea = Attr.Data("t-area");

    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Class("add-bar"u8); h.Set(Attr.Href, "#quick-add");
        h.Open(Tag.Span); h.Class("plus"u8); Icon.Write(ref h, Ic.Plus); h.Close(Tag.Span);
        h.T("up.add");
        h.Close(Tag.A);
        h.Open(Tag.Section); h.Class("quick-sheet"u8); h.Set(Attr.Id, "quick-add"); h.AttrT(Attr.AriaLabel, "up.add");
        h.Set(Words, JsonSerializer.Serialize(new
        {
            a = words.Areas.Select(x => new { n = x.Name, h = x.Household }),
            l = words.Labels.Select(x => x.Name),
            p = words.People.Select(x => x.Name),
        }));
        h.AttrT(TToday, "qa.today"); h.AttrT(TTomorrow, "qa.tomorrow"); h.AttrT(TDay, "qa.day"); h.AttrT(TPrio, "qa.priority"); h.AttrT(TArea, "qa.area");
        h.Open(Tag.A); h.Class("qa-scrim"u8); h.Set(Attr.Href, "#"); h.AttrT(Attr.AriaLabel, "common.cancel"); h.Set(Attr.Tabindex, "-1"); h.Close(Tag.A);
        h.Open(Tag.Div); h.Class("qa-card"u8);
        new Form("/capture", new QuickField(), new HiddenField("next", next), new Button("capture.add", ButtonKind.Primary) { IconName = "up", IconOnly = true }) { Id = "quick-form", Layout = "" }.Write(ref h);
        h.Open(Tag.Div); h.Class("qa-chips"u8); h.Close(Tag.Div);
        // the icons of the chips, for the script to copy (the sprite is the base's, an icon is written by Icon.Write only)
        h.Open(Tag.Div); h.Class("qa-icons"u8); h.Set(Attr.Hidden, "");
        foreach (var name in new[] { Ic.Clock, Ic.Star, "home" }) { h.Open(Tag.Span); h.Set(IconName, name); Icon.Write(ref h, name); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
        h.Use("p/QuickAdd.js");
    }

    /// <summary>The field: a textarea of two lines (an own id, so it does not clash with the wide add row's field), the label for screen readers.</summary>
    private sealed class QuickField : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("qa-field"u8);
            h.Open(Tag.Label); h.Class("sr-only"u8); h.Set(Attr.For, "qa-text"); h.T("capture.label"); h.Close(Tag.Label);
            h.Open(Tag.Textarea); h.Class("qa-input"u8); h.Set(Attr.Id, "qa-text"); h.Set(Attr.NameOf, "text"); h.Set(Attr.Rows, "2"); h.Set(Attr.Maxlength, "400"); h.Flag(Attr.Required);
            h.AttrT(Attr.Placeholder, "qa.placeholder"); h.Set(Attr.Autocomplete, "off");
            h.Close(Tag.Textarea);
            h.Close(Tag.Div);
        }
    }
}
