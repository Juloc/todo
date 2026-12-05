using Base.Core;
using Todo.Logic;

namespace Todo.Tests;

/// <summary>The file calendar's export makes, read and checked (<see cref="CalendarFile"/>, pure: no database).</summary>
public class CalendarFileTests
{
    internal static readonly Guid Anna = Guid.Parse("00000000-0000-7000-8000-00000000c001"), Ben = Guid.Parse("00000000-0000-7000-8000-00000000c002");
    internal static readonly Guid Garden = Guid.Parse("00000000-0000-7000-8000-00000000d001");
    internal static readonly Guid T1 = Guid.Parse("00000000-0000-7000-8000-00000000e001"), T2 = Guid.Parse("00000000-0000-7000-8000-00000000e002"),
        T3 = Guid.Parse("00000000-0000-7000-8000-00000000e003"), T4 = Guid.Parse("00000000-0000-7000-8000-00000000e004");

    /// <summary>Two people, one area of Anna's, four tasks: Anna's open one (all fields), Anna's done one, Ben's open one without optional fields, Anna's dropped one.</summary>
    internal static string Valid(string tasksExtra = "", string version = "1") => $$"""
        {
          "version": {{version}},
          "exportedAt": "2026-12-05T08:00:00Z",
          "people": [{"id": "{{Anna}}", "name": "Anna"}, {"id": "{{Ben}}", "name": "ben"}],
          "areas": [{"id": "{{Garden}}", "personId": "{{Anna}}", "name": "Garden", "hue": 120}],
          "tasks": [
            {"id": "{{T1}}", "personId": "{{Anna}}", "areaId": "{{Garden}}", "title": "Prune the roses", "note": "Use the long shears", "minutes": 90, "minPartMinutes": 30, "splittable": true,
             "dueOn": "2026-12-20", "notBefore": "2026-12-10", "priority": 1, "state": "open", "source": "hand", "createdAt": "2026-11-01T10:00:00Z", "updatedAt": "2026-11-02T10:00:00Z"},
            {"id": "{{T2}}", "personId": "{{Anna}}", "title": "Call the plumber", "note": "", "minutes": 15, "splittable": false, "priority": 2, "state": "done", "source": "hand",
             "doneAt": "2026-11-20T15:30:00Z", "createdAt": "2026-11-01T10:00:00Z", "updatedAt": "2026-11-20T15:30:00Z"},
            {"id": "{{T3}}", "personId": "{{Ben}}", "title": "Fix the bike", "note": "", "minutes": 45, "splittable": false, "priority": 3, "state": "open", "source": "google_tasks", "createdAt": "2026-11-03T10:00:00Z", "updatedAt": "2026-11-03T10:00:00Z"},
            {"id": "{{T4}}", "personId": "{{Anna}}", "title": "Old idea", "note": "", "minutes": 30, "splittable": false, "priority": 2, "state": "dropped", "source": "hand", "createdAt": "2026-10-01T10:00:00Z", "updatedAt": "2026-10-02T10:00:00Z"}{{tasksExtra}}
          ]
        }
        """;

    /// <summary>A task object of Ben's (all required fields) with the given fields set or replaced, as the text to put after the four tasks of <see cref="Valid"/>.</summary>
    private static string More(string id, params (string Name, object? Value)[] fields)
    {
        var o = new Dictionary<string, object?>
        {
            ["id"] = id, ["personId"] = Ben, ["title"] = "More", ["note"] = "", ["minutes"] = 20, ["splittable"] = false, ["priority"] = 2, ["state"] = "open", ["source"] = "hand",
            ["createdAt"] = "2026-11-03T10:00:00Z", ["updatedAt"] = "2026-11-03T10:00:00Z",
        };
        foreach (var (name, value) in fields) o[name] = value;
        return ", " + System.Text.Json.JsonSerializer.Serialize(o);
    }

    [Fact]
    public void A_good_file_is_read_with_every_field()
    {
        var r = CalendarFile.Parse(Valid());
        Assert.True(r.Ok, r.Error?.Message);
        var f = r.Value;
        Assert.Equal(2, f.People.Length);
        Assert.Single(f.Areas);
        Assert.Equal(4, f.Tasks.Length);
        var t = f.Tasks[0];
        Assert.Equal((Anna, Garden, "Prune the roses", "Use the long shears", 90, 30, true), (t.PersonId, t.AreaId, t.Title, t.Note, t.Minutes, t.MinPartMinutes, t.Splittable) switch { var (a, b, c, d, e, g, h) => (a, b!.Value, c, d, e, g!.Value, h) });
        Assert.Equal((new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 10), 1, "open"), (t.DueOn!.Value, t.NotBefore!.Value, t.Priority, t.State));
        Assert.Null(f.Tasks[2].MinPartMinutes);
        Assert.Null(f.Tasks[2].AreaId);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 15, 30, 0, TimeSpan.Zero), f.Tasks[1].DoneAt);
        Assert.Equal(0, f.Shortened);
        var counts = f.Counts();
        Assert.Equal((1, 1, 1, 1), (counts[0].Open, counts[0].Done, counts[0].Dropped, counts[0].Areas));
        Assert.Equal((1, 0, 0, 0), (counts[1].Open, counts[1].Done, counts[1].Dropped, counts[1].Areas));
    }

    [Theory]
    [InlineData("", "calendar.file_json")]
    [InlineData("   ", "calendar.file_json")]
    [InlineData("this is not json", "calendar.file_json")]
    [InlineData("{\"version\": 1,", "calendar.file_json")]
    [InlineData("[]", "calendar.file_shape")]
    [InlineData("{}", "calendar.file_shape")]
    [InlineData("{\"version\": \"1\"}", "calendar.file_shape")]
    [InlineData("{\"version\": 1}", "calendar.file_shape")]
    [InlineData("{\"version\": 1, \"people\": [], \"areas\": [], \"tasks\": [5]}", "calendar.file_shape")]
    public void A_file_that_is_not_the_export_is_refused_with_a_code(string text, string code)
    {
        var r = CalendarFile.Parse(text);
        Assert.False(r.Ok);
        Assert.Equal(code, r.Error!.Code);
    }

    [Fact]
    public void Only_version_one_is_known()
    {
        Assert.Equal("calendar.file_version", CalendarFile.Parse(Valid(version: "2")).Error!.Code);
        Assert.Equal("calendar.file_version", CalendarFile.Parse(Valid(version: "0")).Error!.Code);
    }

    [Fact]
    public void A_file_over_the_cap_is_refused_before_it_is_read()
    {
        var r = CalendarFile.Parse(new string('a', CalendarFile.MaxBytes + 1));
        Assert.Equal((ErrorKind.TooLarge, "calendar.file_big"), (r.Error!.Kind, r.Error.Code));
        // multi-byte characters count as bytes, not as characters
        Assert.Equal("calendar.file_big", CalendarFile.Parse("\"" + new string('ä', CalendarFile.MaxBytes / 2 + 1) + "\"").Error!.Code);
    }

    [Fact]
    public void Too_many_people_are_refused()
    {
        var people = string.Join(",", Enumerable.Range(1, CalendarFile.MaxPeople + 1).Select(k => $"{{\"id\": \"00000000-0000-7000-8000-{k:000000000000}\", \"name\": \"p{k}\"}}"));
        var r = CalendarFile.Parse($"{{\"version\": 1, \"people\": [{people}], \"areas\": [], \"tasks\": []}}");
        Assert.Equal("calendar.file_many", r.Error!.Code);
    }

    [Fact]
    public void The_task_the_cases_start_from_is_right()
    {
        var r = CalendarFile.Parse(Valid(More("00000000-0000-7000-8000-00000000e005")));
        Assert.True(r.Ok, r.Error?.Message);
        Assert.Equal(5, r.Value.Tasks.Length);
    }

    public static TheoryData<string, object?> WrongFields => new()
    {
        { "personId", "00000000-0000-7000-8000-00000000ffff" },       // a person that is not in the file
        { "areaId", "00000000-0000-7000-8000-00000000ffff" },         // an area that is not in the file
        { "areaId", "00000000-0000-7000-8000-00000000d001" },         // Anna's area on Ben's task
        { "state", "finished" },
        { "dueOn", "20.12.2026" },
        { "id", "not-an-id" },
        { "title", "   " },
        { "splittable", "yes" },
        { "minutes", "ninety" },
        { "minutes", null },                                           // no size
        { "createdAt", null },                                         // no creation time
        { "updatedAt", "yesterday" },
    };

    [Theory]
    [MemberData(nameof(WrongFields))]
    public void A_task_that_does_not_fit_makes_the_whole_file_refused(string field, object? value)
    {
        var r = CalendarFile.Parse(Valid(More("00000000-0000-7000-8000-00000000e005", (field, value))));
        Assert.False(r.Ok);
        Assert.Equal("calendar.file_shape", r.Error!.Code);
    }

    [Fact]
    public void The_same_task_or_person_twice_is_refused()
    {
        Assert.Equal("calendar.file_shape", CalendarFile.Parse(Valid(More(T1.ToString()))).Error!.Code);
        Assert.Equal("calendar.file_shape", CalendarFile.Parse(Valid().Replace(Ben.ToString(), Anna.ToString())).Error!.Code);
    }

    [Fact]
    public void Long_texts_are_cut_and_counted_and_numbers_are_moved_into_todos_range()
    {
        var r = CalendarFile.Parse(Valid(More("00000000-0000-7000-8000-00000000e005", ("title", new string('t', 250)), ("note", new string('n', 2500)), ("minutes", 9000), ("minPartMinutes", 9500), ("splittable", true), ("priority", 7))));
        Assert.True(r.Ok, r.Error?.Message);
        var t = r.Value.Tasks[4];
        Assert.Equal((200, 2000, 600, 600, 3), (t.Title.Length, t.Note.Length, t.Minutes, t.MinPartMinutes!.Value, t.Priority));
        Assert.Equal(2, r.Value.Shortened);
    }

    [Fact]
    public void A_done_task_without_a_time_is_done_when_it_was_last_changed_and_an_open_one_has_none()
    {
        var extra = More("00000000-0000-7000-8000-00000000e005", ("title", "Done without a time"), ("state", "done"), ("updatedAt", "2026-11-09T10:00:00Z"))
            + More("00000000-0000-7000-8000-00000000e006", ("title", "Open with a time"), ("doneAt", "2026-11-09T10:00:00Z"));
        var r = CalendarFile.Parse(Valid(extra));
        Assert.True(r.Ok, r.Error?.Message);
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero), r.Value.Tasks[4].DoneAt);
        Assert.Null(r.Value.Tasks[5].DoneAt);
    }

    [Fact]
    public void A_byte_order_mark_and_unknown_fields_do_no_harm()
    {
        var text = "﻿" + Valid().Replace("\"hue\": 120", "\"hue\": 120, \"colour\": \"green\"");
        Assert.True(CalendarFile.Parse(text).Ok);
    }

    [Theory]
    [InlineData("createdAt", "1999-12-31T23:59:59Z")]
    [InlineData("updatedAt", "0001-01-01T00:00:00Z")]
    [InlineData("updatedAt", "2101-01-01T00:00:00Z")]
    [InlineData("doneAt", "9999-12-31T23:59:59Z")]
    [InlineData("dueOn", "0001-01-01")]
    [InlineData("notBefore", "2101-01-01")]
    public void A_time_or_day_outside_2000_to_2100_refuses_the_file_with_the_field_named(string field, string value)
    {
        var r = CalendarFile.Parse(Valid(More("00000000-0000-7000-8000-00000000e005", ("state", "done"), (field, value))));
        Assert.False(r.Ok);
        Assert.Equal("calendar.file_shape", r.Error!.Code);
        Assert.Contains(field, r.Error.Message);
    }
}
