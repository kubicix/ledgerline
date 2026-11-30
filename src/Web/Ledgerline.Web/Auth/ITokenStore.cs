using System.Diagnostics.CodeAnalysis;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Server-side tokens per Keycloak session id (<see cref="AuthClaims.SessionId"/>). Registered as a singleton so that
/// circuits and the HTTP handlers created by IHttpClientFactory, which live in different DI scopes, see the same tokens.
/// </summary>
public interface ITokenStore
{
    /// <summary>Stores the tokens of a sign-in or of a refresh. Does nothing for a session that was ended.</summary>
    [SuppressMessage("Naming", "CA1716", Justification = "The token seam names this member Set; the store is only implemented in C#.")]
    void Set(string sessionId, UserTokens tokens);

    /// <summary>
    /// Adds the tokens only if the session has no entry and was not ended; never overwrites. Used to re-seed the store
    /// from the auth cookie after a restart.
    /// </summary>
    bool TrySeed(string sessionId, UserTokens tokens);

    bool TryGet(string sessionId, [MaybeNullWhen(false)] out UserTokens tokens);

    /// <summary>Removes the tokens and ends the session, so a later <see cref="TrySeed"/> for it is refused.</summary>
    void Remove(string sessionId);
}
