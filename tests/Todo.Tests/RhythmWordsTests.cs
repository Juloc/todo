using Base.Ui;
using Microsoft.Extensions.DependencyInjection;
using Todo.Components;
using Todo.Data;

namespace Todo.Tests;

/// <summary>The one wording of a rhythm, in both languages.</summary>
public class RhythmWordsTests
{
    [Fact]
    public async Task Every_rhythm_reads_like_a_person_says_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var catalog = kit.App.Services.GetRequiredService<TextCatalog>();
        var (de, en) = (catalog.For("de", null), catalog.For("en", null));
        (Rule? Rule, string De, string En)[] table =
        [
            (null, "nie", "never"),
            (new("every", 1, "day", 0), "jeden Tag", "every day"),
            (new("every", 5, "day", 0), "alle 5 Tage", "every 5 days"),
            (new("every", 1, "week", 0), "jede Woche", "every week"),
            (new("every", 2, "week", 0), "alle 2 Wochen", "every 2 weeks"),
            (new("weekdays", 1, "week", 1), "jeden Montag", "every Monday"),
            (new("weekdays", 2, "week", 1), "jeden zweiten Montag", "every second Monday"),
            (new("weekdays", 3, "week", 9), "alle 3 Wochen am Montag und Donnerstag", "every 3 weeks on Monday and Thursday"),
            (new("weekdays", 1, "week", 31), "jeden Werktag", "every weekday"),
            (new("every", 1, "month", 0), "jeden Monat", "every month"),
            (new("every", 1, "month", 8), "am ersten Montag im Monat", "on the first Monday of the month"),
            (new("every", 3, "month", 44), "alle 3 Monate am letzten Freitag", "every 3 months on the last Friday"),
            (new("every", 12, "month", 0), "jedes Jahr", "every year"),
            (new("every", 24, "month", 0), "alle 2 Jahre", "every 2 years"),
            (new("after", 5, "day", 0), "alle 5 Tage, ab dem Erledigen", "every 5 days, after it is done"),
            (new("after", 1, "week", 0), "jede Woche, ab dem Erledigen", "every week, after it is done"),
        ];
        Assert.Equal(table.Select(r => r.De), table.Select(r => Bits.RuleWords(de, r.Rule)));
        Assert.Equal(table.Select(r => r.En), table.Select(r => Bits.RuleWords(en, r.Rule)));
    }
}
