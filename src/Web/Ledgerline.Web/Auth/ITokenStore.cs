using System.Diagnostics.CodeAnalysis;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Server-side tokens per Keycloak session id (<see cref="AuthClaims.SessionId"/>). Registered as a singleton so that
/// circuits and the HTTP handlers created by IHttpClientFactory, which live in different DI scopes, see the same tokens.
/// </summary>
public interface ITokenStore
{
    /// <summary>
    /// The sign-in write: always stores and clears an ended mark. Keycloak's sid names the SSO session, so a new login can
    /// carry the sid of a session that was ended here. Only the OIDC sign-in calls it.
    /// </summary>
    [SuppressMessage("Naming", "CA1716", Justification = "The token seam names this member Set; the store is only implemented in C#.")]
    void Set(string sessionId, UserTokens tokens);

    /// <summary>
    /// Adds the tokens only if the session has no entry and was not ended; never overwrites. Used to re-seed the store
    /// from the auth cookie after a restart.
    /// </summary>
    bool TrySeed(string sessionId, UserTokens tokens);

    /// <summary>
    /// The refresh write, a compare-and-set: stores <paramref name="refreshed"/> only while the session's entry is still
    /// <paramref name="expected"/> (the tokens the refresh started from). Returns false when the entry is gone (logout),
    /// was replaced by a new sign-in, or the session was ended.
    /// </summary>
    bool TryReplace(string sessionId, UserTokens expected, UserTokens refreshed);

    bool TryGet(string sessionId, [MaybeNullWhen(false)] out UserTokens tokens);

    /// <summary>
    /// The logout write: removes the tokens and ends the session, so a later <see cref="TrySeed"/> or <see cref="TryReplace"/>
    /// for it is refused. A sign-in <see cref="Set"/> clears the mark.
    /// </summary>
    void Remove(string sessionId);

    /// <summary>
    /// The failed-refresh write, a compare-and-set like <see cref="TryReplace"/>: removes the tokens and ends the session
    /// (as <see cref="Remove"/>) only while the session's entry is still <paramref name="expected"/> (the tokens the refresh
    /// started from). Returns false and changes nothing when the entry is gone or was replaced by a new sign-in.
    /// </summary>
    bool TryEnd(string sessionId, UserTokens expected);
}
