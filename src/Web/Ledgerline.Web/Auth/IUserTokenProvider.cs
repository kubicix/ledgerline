namespace Ledgerline.Web.Auth;

/// <summary>
/// Returns a usable access token for a Keycloak session id, refreshing it when needed. Components pass the
/// <see cref="AuthClaims.SessionId"/> claim from the cascading AuthenticationState, never from HttpContext.
/// </summary>
public interface IUserTokenProvider
{
    /// <summary>
    /// The access token, valid for at least 30 more seconds; or <c>null</c> when the session has no tokens or the
    /// refresh failed, in which case the user has to log in again.
    /// </summary>
    ValueTask<string?> GetAccessTokenAsync(string sessionId, CancellationToken ct);
}
