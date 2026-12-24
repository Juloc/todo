using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Todo.Services;

namespace Todo.Tests;

/// <summary>The app with two people for the tests of "Aufräumen": the services run as a person, items are made with days counted from the app's today.</summary>
internal sealed class TidyKit : IAsyncDisposable
{
    public AppKit Kit { get; private set; } = null!;
    public (Guid Id, string Token) Anna { get; private set; }
    public (Guid Id, string Token) Ben { get; private set; }
    public DateOnly Today { get; private set; }
    public DateOnly Monday { get; private set; }

    public static async Task<TidyKit> StartAsync(Func<Base.Web.BaseAppOptions, Base.Web.BaseAppOptions>? options = null, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? more = null)
    {
        var t = new TidyKit { Kit = await AppKit.StartAsync(background: false, more: more, options: options) };
        t.Anna = await t.Kit.AddPersonAsync("anna", "admin");
        t.Ben = await t.Kit.AddPersonAsync("ben", "member");
        var list = await t.ListAsync(t.Anna);
        (t.Today, t.Monday) = (list.Today, list.Monday);
        return t;
    }

    public ValueTask DisposeAsync() => Kit.DisposeAsync();

    public T Svc<T>() where T : class => Kit.App.Services.GetRequiredService<T>();

    public async Task<TidyList> ListAsync((Guid Id, string Token) who, Guid? one = null) => (await Kit.RunAsync(who.Token, Svc<ReadTidy>(), new TidyQuery(one))).Value;

    public Task<Result<TidyApplied>> ApplyAsync((Guid Id, string Token) who, Guid run, int act, params (Guid Item, string What)[] items) =>
        Kit.RunAsync(who.Token, Svc<ApplyTidy>(), new TidyInput(run, act, [.. items.Select(i => new TidyChoice(i.Item, i.What))]));

    public Task<Result<TidyUndone>> UndoAsync((Guid Id, string Token) who, Guid run, int? act = null) => Kit.RunAsync(who.Token, Svc<UndoTidy>(), new TidyUndoInput(run, act));

    public async Task<TidyState> StateAsync((Guid Id, string Token) who) => (await Kit.RunAsync(who.Token, Svc<ReadTidyState>(), new None())).Value;

    /// <summary>A one-off item, <paramref name="late"/> days overdue (negative: ahead).</summary>
    public async Task<Guid> TaskAsync(Guid? owner, int late, string title = "Task")
    {
        var id = Guid.CreateVersion7();
        await Kit.SqlAsync("insert into item (id, owner_id, title, due_on) values ($1, $2, $3, $4)", id, owner, title, Today.AddDays(-late));
        return id;
    }

    /// <summary>A repeating item that started <paramref name="startedAgo"/> days ago.</summary>
    public async Task<Guid> ChoreAsync(Guid? owner, int startedAgo, string kind = "every", int n = 1, string unit = "week", int days = 0, string title = "Chore")
    {
        var id = Guid.CreateVersion7();
        await Kit.SqlAsync("insert into item (id, owner_id, title, rule_kind, rule_n, rule_unit, rule_days, starts_on) values ($1, $2, $3, $4, $5, $6, $7, $8)",
            id, owner, title, kind, (short)n, unit, (short)days, Today.AddDays(-startedAgo));
        return id;
    }

    public async Task<object?> ColumnAsync(Guid item, string column) => await Kit.SqlAsync($"select {column} from item where id = $1", item);

    public async Task<bool> DayIsAsync(Guid item, string column, DateOnly day) => (bool)(await Kit.SqlAsync($"select {column} = $2 from item where id = $1", item, day))!;

    /// <summary>Everything an act may change, of all items and completions, without the version.</summary>
    public async Task<string> PrintAsync() => (string)(await Kit.SqlAsync("""
        select coalesce(string_agg(id::text || state || coalesce(due_on::text, '-') || coalesce(starts_on::text, '-') || coalesce(not_before::text, '-') || coalesce(due_time::text, '-'), ',' order by id), '')
               || '#' || (select count(*) from completion)::text from item
        """))!;
}
