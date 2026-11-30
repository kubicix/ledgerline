using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Ledgerline.Web.Auth;

/// <summary>Reads tokens and roles out of what the OIDC handler gives the app at sign-in.</summary>
public static class SessionTokens
{
    /// <summary>The tokens the OIDC handler saved in the auth cookie (<c>SaveTokens</c>), or <c>null</c> when there are none.</summary>
    public static UserTokens? FromProperties(AuthenticationProperties properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        var accessToken = properties.GetTokenValue("access_token");
        if (string.IsNullOrEmpty(accessToken)) return null;
        // A missing or unreadable expiry counts as expired, so the provider refreshes first.
        var expiresAt = DateTimeOffset.TryParse(properties.GetTokenValue("expires_at"), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTimeOffset.MinValue;
        return new UserTokens(accessToken, properties.GetTokenValue("refresh_token"), expiresAt);
    }

    /// <summary>
    /// The realm roles in the access token. The realm's role mapper adds them to the access token and userinfo, not to
    /// the ID token. The signature is not checked here: the token comes straight from the token endpoint over the
    /// backchannel, and the gateway and services validate it on every call.
    /// </summary>
    public static IReadOnlyList<string> RolesOf(string accessToken) =>
        new JsonWebToken(accessToken).Claims.Where(claim => claim.Type == AuthClaims.Roles).Select(claim => claim.Value).ToArray();
}
