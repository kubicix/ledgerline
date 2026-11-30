using System.Diagnostics.CodeAnalysis;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Server-side tokens per Keycloak session id (<see cref="AuthClaims.SessionId"/>). Registered as a singleton so that
/// circuits and the HTTP handlers created by IHttpClientFactory, which live in different DI scopes, see the same tokens.
/// </summary>
public interface ITokenStore
{
    [SuppressMessage("Naming", "CA1716", Justification = "The token seam names this member Set; the store is only implemented in C#.")]
    void Set(string sessionId, UserTokens tokens);

    bool TryGet(string sessionId, [MaybeNullWhen(false)] out UserTokens tokens);

    void Remove(string sessionId);
}
