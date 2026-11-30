using System.Diagnostics.CodeAnalysis;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Process memory store. Known limits of the demo UI:
/// - It holds the tokens of one web replica only, so the UI runs as a single replica (Blazor Server needs sticky
///   sessions anyway). After a restart the cookie's saved tokens re-seed it.
/// - Ended sessions (logout, failed refresh) are remembered in memory only. A restart forgets them, so the cookie of a
///   logged-out session could re-seed until its access token expires; Keycloak has already ended that session, so the
///   refresh after that fails.
/// - Ended sessions are kept for the life of the process; the growth is bounded by the number of logouts and failed
///   refreshes, which is acceptable for the demo. A new sign-in with the same Keycloak sid clears the mark.
/// - The live tokens of a session that was abandoned without a logout (the browser closed) are never evicted; they stay
///   in memory for the life of the process.
/// - The cookie keeps the tokens from sign-in and a refresh does not rewrite it, so after a restart the re-seed may post
///   an already rotated refresh token and the user then logs in again.
/// </summary>
public sealed class InMemoryTokenStore : ITokenStore
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, UserTokens> tokens = new(StringComparer.Ordinal);
    private readonly HashSet<string> ended = new(StringComparer.Ordinal);

    public void Set(string sessionId, UserTokens tokens)
    {
        lock (gate)
        {
            this.tokens[sessionId] = tokens;
            ended.Remove(sessionId);
        }
    }

    public bool TrySeed(string sessionId, UserTokens tokens)
    {
        lock (gate)
        {
            return !ended.Contains(sessionId) && this.tokens.TryAdd(sessionId, tokens);
        }
    }

    public bool TryReplace(string sessionId, UserTokens expected, UserTokens refreshed)
    {
        lock (gate)
        {
            if (ended.Contains(sessionId) || !tokens.TryGetValue(sessionId, out var current) || current != expected) return false;
            tokens[sessionId] = refreshed;
            return true;
        }
    }

    public bool TryGet(string sessionId, [MaybeNullWhen(false)] out UserTokens tokens)
    {
        lock (gate)
        {
            return this.tokens.TryGetValue(sessionId, out tokens);
        }
    }

    public void Remove(string sessionId)
    {
        lock (gate)
        {
            tokens.Remove(sessionId);
            ended.Add(sessionId);
        }
    }

    public bool TryEnd(string sessionId, UserTokens expected)
    {
        lock (gate)
        {
            if (!tokens.TryGetValue(sessionId, out var current) || current != expected) return false;
            tokens.Remove(sessionId);
            ended.Add(sessionId);
            return true;
        }
    }
}
