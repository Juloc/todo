using System.Net;
using System.Text.RegularExpressions;

namespace Todo.Tests;

/// <summary>Reading and posting the pages of "Aufräumen" in German.</summary>
internal static class TidyPages
{
    public static async Task<string> PageAsync(TidyKit t, string path, string token)
    {
        var request = t.Kit.Get(path, token);
        request.Headers.Add("Accept-Language", "de");
        var response = await t.Kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    public static async Task<string> PostAsync(TidyKit t, string path, string token, params (string, string)[] fields)
    {
        var response = await t.Kit.PostAsync(path, token, fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    public static bool HasKey(string html) => html.Contains("href=\"/tidy?from=", StringComparison.Ordinal);

    public static string Window(string way, Guid run, int act) => $"/tidy?from=%2F&way={way}&run={run:D}&act={act}";

    public static string Hidden(string html, string name) => Regex.Match(html, $"name=\"{name}\" value=\"([^\"]*)\"").Groups[1].Value;
}
