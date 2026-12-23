using Base.Ui;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Todo.Logic;
using Todo.Pages;

namespace Todo.Tests;

/// <summary>The pure rules of the item form: the one "Für wen?" mapped onto the old fields, the chore's first day, and the history line (F32).</summary>
public class FormLogicTests
{
    private static readonly Guid Sam = Guid.Parse("00000000-0000-7000-8000-0000000000a1"), Alex = Guid.Parse("00000000-0000-7000-8000-0000000000a2");
    private static readonly DateOnly Today = new(2026, 12, 12);

    private static FormData Post(params (string Name, string[] Values)[] fields) =>
        new(new FormCollection(fields.ToDictionary(f => f.Name, f => new StringValues(f.Values))));

    private static (string, string[]) F(string name, params string[] values) => (name, values);

    [Fact]
    public void Haushalt_and_Ich_map_onto_whose_and_nobody_is_given_it()
    {
        var house = ItemForm.Read(Post(F("title", "x"), F("kind", "task"), F("who", "household"), F("shared", "1")), null, 0, Today);
        Assert.True(house.Household); Assert.Null(house.ForWhom!.Assignee); Assert.Empty(house.ForWhom.Rotation);
        var mine = ItemForm.Read(Post(F("title", "x"), F("kind", "task"), F("who", "mine")), null, 0, Today);
        Assert.False(mine.Household); Assert.Null(mine.ForWhom!.Assignee);
    }

    [Fact]
    public void A_person_is_given_a_household_item_and_a_stray_rotation_list_is_dropped()
    {
        var i = ItemForm.Read(Post(F("title", "x"), F("kind", "chore"), F("comes", "every"), F("who", Alex.ToString("D")), F("rota", Sam.ToString("D"), Alex.ToString("D"))), null, 0, Today);
        Assert.True(i.Household); Assert.Equal(Alex, i.ForWhom!.Assignee); Assert.Empty(i.ForWhom.Rotation);
    }

    [Fact]
    public void Reihum_takes_the_rotation_list_in_order_but_only_for_a_chore()
    {
        var chore = ItemForm.Read(Post(F("title", "x"), F("kind", "chore"), F("comes", "every"), F("who", "rota"), F("rota", Sam.ToString("D"), Alex.ToString("D"))), null, 0, Today);
        Assert.Equal([Sam, Alex], chore.ForWhom!.Rotation); Assert.Null(chore.ForWhom.Assignee);
        var task = ItemForm.Read(Post(F("title", "x"), F("kind", "task"), F("who", "rota"), F("rota", Sam.ToString("D"), Alex.ToString("D"))), null, 0, Today);
        Assert.Empty(task.ForWhom!.Rotation); Assert.True(task.Household);
    }

    [Fact]
    public void An_old_post_without_the_chooser_still_reads_whose_assignee_and_rota()
    {
        var old = ItemForm.Read(Post(F("title", "x"), F("whose", "mine"), F("assignee", Sam.ToString("D")), F("comes", "every"), F("rota", Sam.ToString("D"), Alex.ToString("D"))), null, 0, Today);
        Assert.False(old.Household); Assert.Equal(Sam, old.ForWhom!.Assignee); Assert.Equal(2, old.ForWhom.Rotation.Length);
        Assert.False(ItemForm.Read(Post(F("title", "x"), F("who", "garbage"), F("whose", "mine")), null, 0, Today).Household);
    }

    [Fact]
    public void A_person_chosen_is_still_checked_by_the_service_the_form_only_carries_the_id()
    {
        // the protection (who may be given an item) lives in Family.ApplyAssignmentAsync as before; here the id of an outsider reaches it unchanged
        var outsider = Guid.NewGuid();
        Assert.Equal(outsider, ItemForm.Read(Post(F("title", "x"), F("who", outsider.ToString("D"))), null, 0, Today).ForWhom!.Assignee);
    }

    [Fact]
    public void The_chooser_starts_on_what_the_item_is()
    {
        Assert.Equal("household", ForWhom.Start(true, null, false));
        Assert.Equal("mine", ForWhom.Start(false, null, false));
        Assert.Equal("mine:" + Sam.ToString("D"), ForWhom.Start(false, Sam, false));
        Assert.Equal("mine-rota", ForWhom.Start(false, null, true));
        Assert.Equal(Sam.ToString("D"), ForWhom.Start(true, Sam, false));
        Assert.Equal("rota", ForWhom.Start(true, Sam, true));
    }

    [Fact]
    public void A_private_item_given_to_a_person_or_rotating_stays_private_and_keeps_its_assignment()
    {
        var given = ItemForm.Read(Post(F("title", "x"), F("kind", "task"), F("who", ForWhom.Start(false, Sam, false))), null, 0, Today);
        Assert.False(given.Household); Assert.Equal(Sam, given.ForWhom!.Assignee); Assert.Empty(given.ForWhom.Rotation);
        var rota = ItemForm.Read(Post(F("title", "x"), F("kind", "chore"), F("comes", "every"), F("n", "7"), F("unit", "day"), F("who", ForWhom.Start(false, null, true)), F("rota", Sam.ToString("D"), Alex.ToString("D"))), null, 0, Today);
        Assert.False(rota.Household); Assert.Null(rota.ForWhom!.Assignee); Assert.Equal([Sam, Alex], rota.ForWhom.Rotation);
    }

    [Fact]
    public void A_chore_starts_on_Erster_Tag_whatever_the_hidden_day_buttons_carry()
    {
        var chore = ItemForm.Read(Post(F("title", "x"), F("kind", "chore"), F("comes", "every"), F("n", "7"), F("unit", "day"), F("dayq", "tomorrow"), F("starts", "2026-12-20")), null, 0, Today);
        Assert.Equal(new DateOnly(2026, 12, 20), chore.StartsOn);
        var task = ItemForm.Read(Post(F("title", "x"), F("kind", "task"), F("dayq", "tomorrow")), null, 0, Today);
        Assert.Equal(new DateOnly(2026, 12, 13), task.DueOn);
    }

    [Fact]
    public void No_day_takes_the_day_away_and_a_form_without_the_buttons_keeps_its_date()
    {
        var none = ItemForm.Read(Post(F("title", "x"), F("kind", "task"), F("dayq", "none"), F("due", "2026-12-20")), null, 0, Today);
        Assert.Null(none.DueOn);
        var plain = ItemForm.Read(Post(F("title", "x"), F("kind", "task"), F("due", "2026-12-20")), null, 0, Today);
        Assert.Equal(new DateOnly(2026, 12, 20), plain.DueOn);
    }

    [Fact]
    public void More_than_twenty_lines_at_once_are_refused_in_words()
    {
        Assert.Null(new Todo.Services.CaptureLinesInput(string.Join('\n', Enumerable.Range(1, 20))).Check());
        Assert.Equal("too_many_lines", new Todo.Services.CaptureLinesInput(string.Join('\n', Enumerable.Range(1, 21))).Check()!.Fields!["text"]);
    }

    [Fact]
    public void The_history_line_never_pairs_a_day_with_zero_times()
    {
        Assert.Null(HistoryLine.Of(null, 0));
        Assert.Null(HistoryLine.Of(Today, 0));
        Assert.Equal(Today, HistoryLine.Of(Today, 3));
    }
}
