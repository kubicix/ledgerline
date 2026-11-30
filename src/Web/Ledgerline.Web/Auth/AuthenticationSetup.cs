using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Cookie session plus OpenID Connect against Keycloak (public client, authorization code with PKCE). The browser is
/// sent to <c>Auth:Authority</c>; discovery, keys and tokens can go through a separate backchannel address
/// (<c>Auth:MetadataAddress</c>), which the discovery document of the dynamic-backchannel Keycloak points to.
/// </summary>
public static class AuthenticationSetup
{
    public static WebApplicationBuilder AddLedgerlineWebAuthentication(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ITokenStore, InMemoryTokenStore>();
        builder.Services.AddSingleton<IUserTokenProvider, UserTokenProvider>();
        builder.Services.AddHttpClient(UserTokenProvider.HttpClientName);
        builder.Services.AddAuthentication(options =>
            {
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(options =>
            {
                options.Events.OnValidatePrincipal = ValidatePrincipalAsync;
                options.AccessDeniedPath = "/access-denied";
            })
            .AddOpenIdConnect(options =>
            {
                options.Authority = configuration["Auth:Authority"] ?? throw new InvalidOperationException("Auth:Authority is required.");
                var metadataAddress = configuration["Auth:MetadataAddress"];
                if (!string.IsNullOrWhiteSpace(metadataAddress)) options.MetadataAddress = metadataAddress;
                options.ClientId = configuration["Auth:ClientId"] ?? throw new InvalidOperationException("Auth:ClientId is required.");
                options.RequireHttpsMetadata = configuration.GetValue("Auth:RequireHttpsMetadata", true);
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.SaveTokens = true;
                options.MapInboundClaims = false;
                options.TokenValidationParameters.NameClaimType = AuthClaims.Name;
                options.TokenValidationParameters.RoleClaimType = AuthClaims.Roles;
                options.Events.OnTokenValidated = TokenValidatedAsync;
            });
        builder.Services.AddAuthorization();
        builder.Services.AddCascadingAuthenticationState();
        return builder;
    }

    /// <summary>Copies the realm roles from the access token and puts the tokens into the store under the session id.</summary>
    private static Task TokenValidatedAsync(TokenValidatedContext context)
    {
        var identity = context.Principal?.Identity as ClaimsIdentity;
        var sessionId = context.Principal?.FindFirst(AuthClaims.SessionId)?.Value;
        var response = context.TokenEndpointResponse;
        if (identity is null || string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(response?.AccessToken))
        {
            context.Fail("The sign-in response has no session id or access token.");
            return Task.CompletedTask;
        }
        foreach (var role in SessionTokens.RolesOf(response.AccessToken))
            if (!identity.HasClaim(AuthClaims.Roles, role)) identity.AddClaim(new Claim(AuthClaims.Roles, role));
        var services = context.HttpContext.RequestServices;
        var expiresIn = int.TryParse(response.ExpiresIn, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;
        services.GetRequiredService<ITokenStore>().Set(sessionId, new UserTokens(response.AccessToken, response.RefreshToken,
            services.GetRequiredService<TimeProvider>().GetUtcNow().AddSeconds(expiresIn)));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Runs on every HTTP request, including the page load that starts a circuit. Re-seeds the store from the cookie
    /// after a restart, and signs the user out when no usable access token can be had (session ended, or expired and
    /// the refresh failed).
    /// </summary>
    private static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var sessionId = context.Principal?.FindFirst(AuthClaims.SessionId)?.Value;
        if (!string.IsNullOrEmpty(sessionId))
        {
            var store = services.GetRequiredService<ITokenStore>();
            // TrySeed never overwrites newer tokens and is refused for an ended session (logout, failed refresh); the
            // provider then finds no tokens and the principal is rejected below.
            if (!store.TryGet(sessionId, out _) && SessionTokens.FromProperties(context.Properties) is { } saved) store.TrySeed(sessionId, saved);
            var accessToken = await services.GetRequiredService<IUserTokenProvider>().GetAccessTokenAsync(sessionId, context.HttpContext.RequestAborted);
            if (accessToken is not null) return;
        }
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
