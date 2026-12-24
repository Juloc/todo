using System.Net;

namespace Todo.Tests;

/// <summary>A rule in words: lower case inside a line, "every year" for twelve months, in a row of a list.</summary>
public class RuleWordsTests
{
    [Fact]
    public async Task A_row_writes_the_rule_in_lower_case_and_twelve_months_as_a_year()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, token) = await kit.AddPersonAsync("anna", "admin");
        await kit.SqlAsync("insert into item (id, title, rule_kind, rule_n, rule_unit, starts_on) values ($1, 'Smoke alarm', 'every', 12, 'month', current_date), ($2, 'Water', 'every', 1, 'week', current_date)", Guid.CreateVersion7(), Guid.CreateVersion7());
        kit.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        var response = await kit.Client.SendAsync(kit.Get("/items", token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains("every year", page);
        Assert.Contains("every week", page);
        Assert.DoesNotContain("Every week", page);
    }
}
