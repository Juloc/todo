using System.Text.Json;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Todo.Components;

/// <summary>
/// To-Do opens where the person was last: the list, an area's or a person's tab. A person setting, one for a computer and one for a phone. The server decides at the call, so nothing jumps: only OPENING the app (the address <c>/</c> alone, not
/// reached from a page of the app, as the browser says with <c>Sec-Fetch-Site</c>) is led on; "Liste" of the navigation is a way inside the app and stays.
/// </summary>
public sealed class LastView(ReadPersonSettings read, SaveSettings save)
{
    public const string Computer = "view_pc", Phone = "view_phone", PersonComputer = "persons_pc", PersonPhone = "persons_phone";

    private IReadOnlyDictionary<string, string>? _stored;

    /// <summary>Whether this is a phone, for the last view only: iPhones and Firefox send no <c>Sec-CH-UA-Mobile</c>, so the word "Mobi" of the User-Agent is the second sign. What a page shows never asks this.</summary>
    public static bool IsPhone(PageContext c) =>
        c.Request.Headers["Sec-CH-UA-Mobile"] == "?1" || c.Request.Headers.UserAgent.ToString().Contains("Mobi", StringComparison.Ordinal);

    private static string Key(bool phone) => phone ? Phone : Computer;

    private static string PersonKey(bool phone) => phone ? PersonPhone : PersonComputer;

    private ValueTask<string?> Stored(PageContext c, bool phone) => Stored(c, Key(phone));

    private async ValueTask<string?> Stored(PageContext c, string key)
    {
        _stored ??= (await c.Run(read, new None())) is { Ok: true } r ? r.Value : null;
        return _stored is not null && _stored.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<string>(json) : null;
    }

    /// <summary>The address to lead the opening of the app to; null: stay.</summary>
    public async ValueTask<string?> Reopen(PageContext c, bool phone)
    {
        var h = c.Request.Headers;
        if (c.Request.Path != "/" || c.Request.QueryString.HasValue) return null;
        if (h["Sec-Fetch-Site"].ToString() is "" or "same-origin" || h["Sec-Fetch-Dest"].ToString() is not ("document" or "iframe")) return null;
        var view = await Stored(c, phone);
        return view is not null && (view.StartsWith("/areas", StringComparison.Ordinal) || view.StartsWith("/persons", StringComparison.Ordinal)) ? view : null;
    }

    /// <summary>Notes the view a person looks at. A search or a filter is not a view; a page fetched ahead is not looked at.</summary>
    /// <param name="person">The tab of "Personen", which that page keeps for itself; null on the others.</param>
    public async ValueTask Remember(PageContext c, bool phone, string view, string? person = null)
    {
        if (c.Request.Query.Keys.Any(k => k != "t") || c.Request.Headers.ContainsKey("Sec-Purpose")) return;
        List<SettingChange> changes = [];
        if (await Stored(c, phone) != view) changes.Add(SettingChange.Text(Key(phone), view));
        if (person is not null && await Stored(c, PersonKey(phone)) != person) changes.Add(SettingChange.Text(PersonKey(phone), person));
        if (changes.Count > 0) await c.Run(save, new SaveSettingsInput(changes));
    }

    /// <summary>The tab of "Personen" the person used last; null: none yet.</summary>
    public ValueTask<string?> Person(PageContext c, bool phone) => Stored(c, PersonKey(phone));
}
