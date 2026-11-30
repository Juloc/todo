using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Todo.Areas;

public sealed record AreaRequest(string? Name, string? Icon, int? Cat);

/// <summary>/api/areas: the areas of the signed-in person (SEC-03: behind the guard; FORM-02: every field checked).</summary>
internal static class AreaEndpoints
{
    public const int MaxName = 60;

    /// <summary>The symbols an area may have: names of the base's icon file (KIT-01) that fit a household.</summary>
    public static readonly string[] Icons =
        ["home", "drop", "flame", "shirt", "cart", "coffee", "paw", "child", "car", "heart", "pill", "school", "briefcase", "gift", "bag", "plug", "sun", "star", "list", "folder"];

    public static void MapAreas(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/areas", async (HttpContext ctx, AreaStore areas) => Results.Ok(new { items = await areas.AllAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapPost("/api/areas", async (AreaRequest body, HttpContext ctx, AreaStore areas) =>
        {
            var me = ctx.Person().UserId;
            var (name, icon, cat, error) = await CheckAsync(body, me, null, areas, ctx.RequestAborted);
            if (error is not null) return error.ToHttp();
            return Results.Ok(await areas.CreateAsync(me, name, icon, cat, ctx.RequestAborted));
        });

        app.MapPut("/api/areas/{id:guid}", async (Guid id, AreaRequest body, HttpContext ctx, AreaStore areas) =>
        {
            var me = ctx.Person().UserId;
            var (name, icon, cat, error) = await CheckAsync(body, me, id, areas, ctx.RequestAborted);
            if (error is not null) return error.ToHttp();
            return await areas.UpdateAsync(me, id, name, icon, cat, ctx.RequestAborted) is { } a ? Results.Ok(a) : Error.NotFound().ToHttp();
        });

        app.MapDelete("/api/areas/{id:guid}", async (Guid id, HttpContext ctx, AreaStore areas) =>
            await areas.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());
    }

    private static async Task<(string, string, int, Error?)> CheckAsync(AreaRequest body, Guid me, Guid? id, AreaStore areas, CancellationToken ct)
    {
        var v = new Validator();
        var name = v.Text("name", body.Name, MaxName);
        var icon = v.OneOf("icon", body.Icon ?? "home", Icons);
        var cat = v.Int("cat", body.Cat ?? 0, 0, 9);
        if (v.Ok && await areas.NameTakenAsync(me, name, id, ct)) v.Fail("name", "taken");
        return (name, icon, cat, v.Error);
    }
}
