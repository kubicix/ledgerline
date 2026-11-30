using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Process memory store. Known limit: it holds the tokens of one web replica only, so the UI runs as a single replica
/// (Blazor Server needs sticky sessions anyway). After a restart the cookie's saved tokens re-seed it.
/// </summary>
public sealed class InMemoryTokenStore : ITokenStore
{
    private readonly ConcurrentDictionary<string, UserTokens> tokens = new(StringComparer.Ordinal);

    public void Set(string sessionId, UserTokens tokens) => this.tokens[sessionId] = tokens;

    public bool TryGet(string sessionId, [MaybeNullWhen(false)] out UserTokens tokens) => this.tokens.TryGetValue(sessionId, out tokens);

    public void Remove(string sessionId) => tokens.TryRemove(sessionId, out _);
}
