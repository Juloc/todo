using Base.Core;
using Base.Service;
using Todo.Logic;

namespace Todo.Services;

/// <summary>The person's choice of reminders (docs/ARCHITECTURE.md, section 10): on or off, the minute of the day (in the installation's zone), and whether they can get any (they signed in through the hub, so the hub knows who they are).</summary>
public sealed record ReminderChoice(bool Enabled, int AtMinute, bool Hub)
{
    public string AtText => $"{AtMinute / 60:00}:{AtMinute % 60:00}";
}

/// <param name="At">The time of day as <c>HH:mm</c>.</param>
public sealed record ReminderInput(bool Enabled, string At)
{
    /// <summary>The minute of the day of "HH:mm", or null when it is none.</summary>
    public static int? Minute(string? at) =>
        at is { Length: 5 } && at[2] == ':' && int.TryParse(at.AsSpan(0, 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var h)
            && int.TryParse(at.AsSpan(3, 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m) && h < 24 && m < 60 ? h * 60 + m : null;
}

/// <summary>Reads the caller's own choice (no row means the defaults: on, 07:30).</summary>
[NoTool("a person's own notification choice is theirs on the page; an AI reads it through read_settings")]
public sealed class ReadReminderChoice : Service<None, ReminderChoice>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override ValueTask<Result<ReminderChoice>> Run(Call<None> c) => ReadAsync(c);

    /// <summary>The read itself, for the page's service and for <see cref="ReadSettings"/> (one statement, one place).</summary>
    internal static async ValueTask<Result<ReminderChoice>> ReadAsync(Call<None> c) =>
        (await c.Sql.QueryAsync($"""
            select coalesce(r.enabled, true), coalesce(r.at_minute, {ReminderRules.DefaultMinute})::int, u.hub_sub is not null
            from users u left join person_reminder r on r.user_id = u.id where u.id = $1
            """, r => new ReminderChoice(r.GetBoolean(0), r.GetInt32(1), r.GetBoolean(2)), c.Ct, c.UserId))[0];
}

/// <summary>Saves the caller's own choice. The row is the person's; nobody else's is ever touched.</summary>
[NoTool("a person's own notification choice is theirs on the page")]
public sealed class SaveReminderChoice : Service<ReminderInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "items.read");

    protected override Error? Validate(ReminderInput input)
    {
        var v = new Validator();
        if (ReminderInput.Minute(input.At) is null) v.Fail("at", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ReminderInput> c)
    {
        await c.Tx.ExecAsync("""
            insert into person_reminder (user_id, enabled, at_minute) values ($1, $2, $3)
            on conflict (user_id) do update set enabled = excluded.enabled, at_minute = excluded.at_minute
            """, c.Ct, c.UserId, c.In.Enabled, (short)ReminderInput.Minute(c.In.At)!.Value);
        return new None();
    }
}
