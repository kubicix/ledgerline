using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Login and logout as plain HTTP endpoints: an interactive circuit cannot start a challenge or a sign-out itself.
/// </summary>
public static class AuthenticationEndpoints
{
    public const string LoginPath = "authentication/login";
    public const string LogoutPath = "authentication/logout";

    public static WebApplication MapLedgerlineAuthenticationEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/" + LoginPath, (string? returnUrl) => TypedResults.Challenge(
            new AuthenticationProperties { RedirectUri = LocalUrlOrRoot(returnUrl) }, [OpenIdConnectDefaults.AuthenticationScheme]));
        app.MapPost("/" + LogoutPath, (HttpContext context, ITokenStore store) => Logout(
                context.User.FindFirst(AuthClaims.SessionId)?.Value,
                context.Features.Get<IAntiforgeryValidationFeature>()?.IsValid == true,
                store))
            .WithMetadata(new RequireAntiforgeryTokenAttribute());
        return app;
    }

    /// <summary>
    /// The logout decision. A request without a session (for example a tab left open after the session died server-side,
    /// whose cookie was rejected) goes to "/" before the antiforgery check: logging it out changes nothing, so it needs no
    /// CSRF protection, and its token was minted for the signed-in user and would fail. A signed-in request needs a valid
    /// antiforgery token.
    /// </summary>
    public static IResult Logout(string? sessionId, bool antiforgeryValid, ITokenStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (string.IsNullOrEmpty(sessionId)) return Results.LocalRedirect("/");
        // The antiforgery middleware only records its result; an endpoint that binds no form has to enforce it.
        // The answer has a body so the status code page re-execution (a POST to a page) does not run.
        if (!antiforgeryValid) return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid antiforgery token");
        store.Remove(sessionId);
        // The OIDC handler ends the Keycloak session with the saved ID token as id_token_hint, then returns to "/".
        return Results.SignOut(new AuthenticationProperties { RedirectUri = "/" },
            [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
    }

    /// <summary>Accepts only a path on this site, so the login cannot be turned into an open redirect.</summary>
    public static string LocalUrlOrRoot(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl[0] == '/' && !returnUrl.StartsWith("//", StringComparison.Ordinal) &&
        !returnUrl.Contains('\\', StringComparison.Ordinal) && !returnUrl.Any(char.IsControl)
            ? returnUrl
            : "/";
}
