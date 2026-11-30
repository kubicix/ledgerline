using System.Diagnostics.CodeAnalysis;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Process memory store. Known limits of the demo UI:
/// - It holds the tokens of one web replica only, so the UI runs as a single replica (Blazor Server needs sticky
///   sessions anyway). After a restart the cookie's saved tokens re-seed it.
/// - Ended sessions (logout, failed refresh) are remembered in memory only. A restart forgets them, so the cookie of a
///   logged-out session could re-seed until its access token expires; Keycloak has already ended that session, so the
///   refresh after that fails.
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
            if (!ended.Contains(sessionId)) this.tokens[sessionId] = tokens;
        }
    }

    public bool TrySeed(string sessionId, UserTokens tokens)
    {
        lock (gate)
        {
            return !ended.Contains(sessionId) && this.tokens.TryAdd(sessionId, tokens);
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
}
