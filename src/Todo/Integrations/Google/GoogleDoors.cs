using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Microsoft.AspNetCore.Http.Features;

namespace Todo.Google;

/// <summary>
/// The two doors of the connect flow, which are not pages (SEC-03), copied in shape from the base's hub sign-in (<c>HubDoors</c>) and from Calendar's Google part.
/// <para>
/// STOPGAP (C-14): "connect an outside account (OAuth 2, PKCE)" belongs to the base, which has no such part yet; marked for the base chief. When it arrives, these two doors,
/// <see cref="GoogleStore"/>'s flow rows and the revoke queue go and todo uses the base's part.
/// </para>
/// <list type="bullet">
/// <item><c>POST /google/connect</c>: the form of a page of a signed-in person (the own origin, the session, the session's form token). Makes the state, the PKCE verifier and a short <c>Lax</c> cookie that binds the flow
/// to this browser, and answers with a page that moves on to Google (<see cref="GoOn"/>: a 303 to another server is refused by <c>form-action 'self'</c>).</item>
/// <item><c>GET /google/callback</c>: Google sends the browser here, OUTSIDE <c>/api</c>: the session cookie is <c>SameSite=Strict</c> and is not sent on that cross-site navigation. The state is looked up (single use, ten minutes, only
/// its hash is stored) and must equal the <c>Lax</c> cookie; the code is stored (encrypted) in the flow and the person goes on to the app, where <see cref="FinishGoogle"/> finishes it under their own session. The flow is spent on the first
/// look, also when the cookie does not match, Google reports an error or the code is missing; every way out is a redirect into the app.</item>
/// </list>
/// </summary>
internal static class GoogleDoors
{
    public const string Connect = "/google/connect", Callback = "/google/callback", Card = "/settings/google", FlowCookie = "gflow";

    public static void MapGoogleDoors(this IEndpointRouteBuilder app)
    {
        app.MapPost(Connect, ConnectAsync).ExcludeFromDescription();
        app.MapGet(Callback, CallbackAsync).ExcludeFromDescription();
    }

    private sealed class GoOnResult(string to) : IResult
    {
        public Task ExecuteAsync(HttpContext ctx) => GoOn.WriteAsync(ctx, ctx.RequestServices.GetRequiredService<TextCatalog>().For(null, ctx.Request.Headers.AcceptLanguage), to);
    }

    private static Task Refuse(HttpContext ctx) => ctx.RequestServices.GetRequiredService<ErrorPages>().WriteAsync(ctx, Error.Forbidden("request.refused", "Request refused."));

    private static string CardWith(string error) => Card + "?google_error=" + Uri.EscapeDataString(error);

    private static CookieOptions FlowOptions(HttpRequest request, TimeSpan maxAge) => new()
    {
        HttpOnly = true, Secure = request.IsHttps, SameSite = SameSiteMode.Lax,      // Lax on purpose: the one cookie that must come along with the navigation from Google
        Path = "/", MaxAge = maxAge, IsEssential = true,
    };

    private static string CookieName(HttpContext ctx) => Cookies.Name(ctx.RequestServices.GetRequiredService<AppId>(), FlowCookie, ctx.Request.IsHttps);

    // ---- connect ----

    private static async Task<IResult> ConnectAsync(HttpContext ctx, GoogleStore store, GoogleClient client, GoogleStandInGuard guard)
    {
        var request = ctx.Request;
        var errors = ctx.RequestServices.GetRequiredService<ErrorPages>();
        if (!RequestChecks.SameOriginForm(request) || !RequestChecks.FetchSiteOk(request)) { await Refuse(ctx); return Results.Empty; }
        if (request.ContentLength > RawDoors.MaxBody) { await errors.WriteAsync(ctx, new Error(ErrorKind.TooLarge, "too_large", "The request is too large.")); return Results.Empty; }
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = RawDoors.MaxBody;
        request.Body = new LimitedBody(request.Body, RawDoors.MaxBody);
        if (!request.HasFormContentType) { await errors.WriteAsync(ctx, Error.Invalid("invalid", "The form could not be read.")); return Results.Empty; }
        IFormCollection form;
        try { form = await request.ReadFormAsync(ctx.RequestAborted); }
        catch (Exception e) when (e is BadHttpRequestException or InvalidDataException) { await errors.WriteAsync(ctx, Error.Invalid("invalid", "The form could not be read.")); return Results.Empty; }

        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        var cookie = request.Cookies[Cookies.SessionName(ctx.RequestServices.GetRequiredService<AppId>(), request.IsHttps)];
        var caller = await scope.ResolveCallerAsync(cookie, ctx.RequestAborted);
        if (caller is null) { await errors.WriteAsync(ctx, Error.Unauthorized()); return Results.Empty; }
        // SEC-04 (c): the session's token in the form; and the permission to change items (the connect sends the person's own items to Google)
        if (!RequestChecks.TokenEquals(form[RequestChecks.TokenField].Count == 1 ? form[RequestChecks.TokenField][0] : null, caller.FormToken) || !scope.Allows("items.write")) { await errors.WriteAsync(ctx, Error.Forbidden("request.refused", "Request refused."), caller); return Results.Empty; }

        var cl = await store.GetClientAsync(ctx.RequestAborted);
        if (cl is null || guard.Refuses(cl.ClientId)) return new GoOnResult(CardWith("google.no_client"));
        var state = GoogleFlow.NewState();
        var verifier = Pkce.NewVerifier();
        var redirect = $"{request.Scheme}://{request.Host}{Callback}";
        await store.SaveFlowAsync(GoogleFlow.StateHash(state), caller.UserId, verifier, GoogleFlow.SessionHash(caller.SessionId), redirect, ctx.RequestAborted);
        ctx.Response.Cookies.Append(CookieName(ctx), state, FlowOptions(request, TimeSpan.FromMinutes(10)));
        return new GoOnResult(client.AuthorizeUrl(cl.ClientId, redirect, state, verifier));
    }

    // ---- callback ----

    private static async Task<IResult> CallbackAsync(HttpContext ctx, GoogleStore store)
    {
        var q = ctx.Request.Query;
        var state = q["state"].Count == 1 ? q["state"][0] ?? "" : "";
        var code = q["code"].Count == 1 ? q["code"][0] ?? "" : "";
        var cookie = ctx.Request.Cookies[CookieName(ctx)] ?? "";
        ctx.Response.Cookies.Delete(CookieName(ctx), FlowOptions(ctx.Request, TimeSpan.Zero));
        if (state.Length is 0 or > 200) return new GoOnResult(CardWith("google.flow"));
        var hash = GoogleFlow.StateHash(state);
        // the browser that began is the one that returns: the Lax cookie holds the same state. Anything else spends the flow.
        var sameBrowser = cookie.Length > 0 && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(cookie), System.Text.Encoding.UTF8.GetBytes(state));
        if (!sameBrowser || q.ContainsKey("error") || code.Length is 0 or > 2048)
        {
            await store.SpendFlowAsync(hash, ctx.RequestAborted);
            return new GoOnResult(CardWith(q.ContainsKey("error") ? "google.denied" : "google.flow"));
        }
        if (!await store.SetFlowCodeAsync(hash, code, ctx.RequestAborted)) return new GoOnResult(CardWith("google.flow"));
        return new GoOnResult(Card + "?finish=1");        // the card shows "Finish connecting", a post under the person's own Strict session
    }
}
