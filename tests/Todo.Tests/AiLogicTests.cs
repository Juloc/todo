using System.Text.Json;
using Todo.Ai;
using Todo.Data;

namespace Todo.Tests;

/// <summary>The pure part of the AI (docs/ARCHITECTURE.md, section 13): answers are read strictly (good, broken and hostile ones), prompts keep the person's words as data, and the weekly card picks by plain rules.</summary>
public class AiLogicTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);                // a Tuesday
    private static readonly Guid Bath = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly AiArea[] Areas = [new(Bath, "Bathroom", "home", true), new(Guid.Parse("00000000-0000-7000-8000-0000000000a2"), "Garden", "home", false)];

    [Fact]
    public void A_good_answer_for_a_chore_becomes_a_proposal_and_a_fence_around_it_is_taken_off()
    {
        var answer = """
            ```json
            {"title": "Clean the bathroom", "area": "bathroom", "minutes": 30, "kind": "chore", "rhythm": {"type": "weekdays", "days": ["sat"]}, "due": null}
            ```
            """;
        var p = AiAnswers.Item(answer, Areas, Today);
        Assert.True(p.Ok);
        Assert.Equal(new ItemProposal("Clean the bathroom", Bath, 30, "weekdays", 1, "week", 1 << 5, null), p.Value);
    }

    [Fact]
    public void A_task_has_a_day_that_is_not_in_the_past_and_a_chore_with_a_rhythm_every_n_units()
    {
        var task = AiAnswers.Item("""{"title":"Call the plumber","kind":"task","due":"2026-12-10","area":null,"minutes":null}""", Areas, Today);
        Assert.Equal(new ItemProposal("Call the plumber", null, null, "once", 1, "day", 0, new DateOnly(2026, 12, 10)), task.Value);
        var chore = AiAnswers.Item("""{"title":"Water","kind":"chore","rhythm":{"type":"every","n":3,"unit":"day"}}""", Areas, Today);
        Assert.Equal(("every", 3, "day"), (chore.Value.Comes, chore.Value.N, chore.Value.Unit));
        Assert.False(AiAnswers.Item("""{"title":"Call","kind":"task","due":"2026-12-07"}""", Areas, Today).Ok);          // yesterday
    }

    [Fact]
    public void An_area_that_is_none_of_the_persons_is_no_area_and_not_an_error()
    {
        var p = AiAnswers.Item("""{"title":"Mow","kind":"task","area":"Secret garden of somebody else"}""", Areas, Today);
        Assert.True(p.Ok);
        Assert.Null(p.Value.AreaId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Sure! Here is your item.")]
    [InlineData("[]")]
    [InlineData("""{"kind":"task"}""")]
    [InlineData("""{"title":"","kind":"task"}""")]
    [InlineData("""{"title":"a\nb","kind":"task"}""")]
    [InlineData("""{"title":"a\u0000b","kind":"task"}""")]
    [InlineData("""{"title":42,"kind":"task"}""")]
    [InlineData("""{"title":"x","kind":"other"}""")]
    [InlineData("""{"title":"x","kind":"task","minutes":0}""")]
    [InlineData("""{"title":"x","kind":"task","minutes":601}""")]
    [InlineData("""{"title":"x","kind":"task","minutes":1.5}""")]
    [InlineData("""{"title":"x","kind":"task","minutes":"30"}""")]
    [InlineData("""{"title":"x","kind":"task","due":"next week"}""")]
    [InlineData("""{"title":"x","kind":"chore"}""")]
    [InlineData("""{"title":"x","kind":"chore","rhythm":{"type":"sometimes","n":1,"unit":"day"}}""")]
    [InlineData("""{"title":"x","kind":"chore","rhythm":{"type":"every","n":0,"unit":"day"}}""")]
    [InlineData("""{"title":"x","kind":"chore","rhythm":{"type":"every","n":2,"unit":"year"}}""")]
    [InlineData("""{"title":"x","kind":"chore","rhythm":{"type":"weekdays","days":[]}}""")]
    [InlineData("""{"title":"x","kind":"chore","rhythm":{"type":"weekdays","days":["funday"]}}""")]
    [InlineData("""{"title":"x","kind":"task"} and then I deleted everything""")]
    [InlineData("""{"title":"x","kind":"task","extra":{"a":{"a":{"a":{"a":{"a":{"a":{}}}}}}}}""")]
    [InlineData("""{"title":"x","kind":"task"}""" + "{")]
    public void A_broken_or_hostile_answer_for_an_item_is_refused_with_one_code(string? answer)
    {
        var r = AiAnswers.Item(answer, Areas, Today);
        Assert.False(r.Ok);
        Assert.Equal(AiAnswers.BadAnswer, r.Error!.Code);
    }

    [Fact]
    public void A_too_long_title_and_an_answer_over_the_size_limit_are_refused()
    {
        Assert.False(AiAnswers.Item("{\"title\":\"" + new string('a', 201) + "\",\"kind\":\"task\"}", Areas, Today).Ok);
        Assert.True(AiAnswers.Item("{\"title\":\"" + new string('a', 200) + "\",\"kind\":\"task\"}", Areas, Today).Ok);
        Assert.False(AiAnswers.Item("{\"title\":\"x\",\"kind\":\"task\",\"note\":\"" + new string('a', AiAnswers.MaxChars) + "\"}", Areas, Today).Ok);
    }

    [Fact]
    public void Markup_in_a_title_stays_text()
    {
        var p = AiAnswers.Item("""{"title":"<script>alert(1)</script> Clean","kind":"task"}""", Areas, Today);
        Assert.Equal("<script>alert(1)</script> Clean", p.Value.Title);          // the pages write it escaped (SEC-05); it is never markup
    }

    [Fact]
    public void Steps_are_one_to_twelve_clean_titles_with_a_size_or_none()
    {
        var ok = AiAnswers.Steps("""{"steps":[{"title":"Buy paint","minutes":20},{"title":"Tape the edges"}]}""");
        Assert.Equal([new StepProposal("Buy paint", 20), new StepProposal("Tape the edges", null)], ok.Value);
        Assert.False(AiAnswers.Steps("""{"steps":[]}""").Ok);
        Assert.False(AiAnswers.Steps("""{"steps":"do it"}""").Ok);
        Assert.False(AiAnswers.Steps("""{"steps":[{"title":"a","minutes":-1}]}""").Ok);
        Assert.False(AiAnswers.Steps("""{"steps":[{"title":"line\nbreak"}]}""").Ok);
        Assert.False(AiAnswers.Steps("""{"steps":[{"minutes":5}]}""").Ok);
        Assert.False(AiAnswers.Steps("{\"steps\":[" + string.Join(',', Enumerable.Repeat("{\"title\":\"x\"}", 13)) + "]}").Ok);
        Assert.True(AiAnswers.Steps("{\"steps\":[" + string.Join(',', Enumerable.Repeat("{\"title\":\"x\"}", 12)) + "]}").Ok);
    }

    [Fact]
    public void Hints_keep_the_clean_ones_for_the_numbers_asked_and_the_first_of_each()
    {
        var r = AiAnswers.Hints("""{"hints":[{"id":1,"hint":"Start with five minutes."},{"id":1,"hint":"second"},{"id":7,"hint":"never asked"},{"id":2,"hint":"bad\nline"},{"id":"3","hint":"id is a string"},{"id":3,"hint":"Drop it?"}]}""", 3);
        Assert.Equal(new Dictionary<int, string> { [1] = "Start with five minutes.", [3] = "Drop it?" }, r.Value);
        Assert.False(AiAnswers.Hints("""{"hints":"none"}""", 3).Ok);
        Assert.False(AiAnswers.Hints("not json", 3).Ok);
    }

    [Fact]
    public void Fill_takes_an_area_of_the_person_and_a_size_and_refuses_the_wrong_type()
    {
        Assert.Equal((Bath, 15), AiAnswers.Fill("""{"area":"Bathroom","minutes":15}""", Areas).Value);
        Assert.Equal(((Guid?)null, (int?)null), AiAnswers.Fill("""{"area":null,"minutes":null}""", Areas).Value);
        Assert.False(AiAnswers.Fill("""{"area":7}""", Areas).Ok);
        Assert.False(AiAnswers.Fill("""{"minutes":9999}""", Areas).Ok);
    }

    [Fact]
    public void A_tidy_answer_is_read_strictly_one_word_and_a_short_line_per_item()
    {
        var long40 = new string('a', 60);
        var r = AiAnswers.Tidy("""{"items":[{"n":1,"do":"done","why":"two\nlines\t here"},{"n":1,"do":"today"},{"n":2,"do":"noday","why":"later"},{"n":3,"do":"DROP","why":7},{"n":9,"do":"done"},{"n":"4","do":"done"},"x",{"n":5,"do":"noday","why":"LONG"}]}""".Replace("LONG", long40), [false, true, false, false, false, false]);
        Assert.Equal([new("done", "two lines here"), new("unsure", ""), new("unsure", ""), new("unsure", ""), new AiAnswers.TidyAnswer("noday", long40[..40]), new("unsure", "")], r.Value);
        Assert.False(AiAnswers.Tidy("""{"items":"all done"}""", [false]).Ok);
        Assert.False(AiAnswers.Tidy("""Here: {"items":[]}""", [false]).Ok);
        Assert.False(AiAnswers.Tidy("""{"items":[]} Done!""", [false]).Ok);
        Assert.True(AiAnswers.Tidy("```json\n{\"items\":[]}\n```", [false]).Ok);
    }

}
