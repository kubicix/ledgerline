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
        app.MapPost("/" + LogoutPath, (HttpContext context, ITokenStore store) =>
        {
            // The antiforgery middleware only records its result; an endpoint that binds no form has to enforce it.
            // The answer has a body so the status code page re-execution (a POST to a page) does not run.
            if (context.Features.Get<IAntiforgeryValidationFeature>()?.IsValid != true)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid antiforgery token");
            if (context.User.FindFirst(AuthClaims.SessionId)?.Value is not { Length: > 0 } sessionId) return Results.LocalRedirect("/");
            store.Remove(sessionId);
            // The OIDC handler ends the Keycloak session with the saved ID token as id_token_hint, then returns to "/".
            return Results.SignOut(new AuthenticationProperties { RedirectUri = "/" },
                [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
        }).WithMetadata(new RequireAntiforgeryTokenAttribute());
        return app;
    }

    /// <summary>Accepts only a path on this site, so the login cannot be turned into an open redirect.</summary>
    public static string LocalUrlOrRoot(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl[0] == '/' && !returnUrl.StartsWith("//", StringComparison.Ordinal) &&
        !returnUrl.Contains('\\', StringComparison.Ordinal) && !returnUrl.Any(char.IsControl)
            ? returnUrl
            : "/";
}
