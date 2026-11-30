using System.Net.Http.Headers;
using Ledgerline.Web.Auth;

namespace Ledgerline.Web.Api;

/// <summary>
/// Adds the signed-in user's access token to a gateway request. Handlers made by IHttpClientFactory live in their own
/// DI scope, not the circuit's, so this one depends only on the singleton <see cref="IUserTokenProvider"/> and learns
/// whose token to use from the request itself: <see cref="LedgerlineApi"/> stores the session id in
/// <see cref="HttpRequestMessage.Options"/> under <see cref="SessionIdKey"/>. Without a session id or a token the
/// request is never sent.
/// </summary>
public sealed class AccessTokenHandler(IUserTokenProvider tokens) : DelegatingHandler
{
    /// <summary>The options key that carries the Keycloak session id (the <c>sid</c> claim) of the caller.</summary>
    public static readonly HttpRequestOptionsKey<string> SessionIdKey = new("Ledgerline.SessionId");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Options.TryGetValue(SessionIdKey, out var sessionId) || string.IsNullOrEmpty(sessionId)) throw new SessionExpiredException();
        var token = await tokens.GetAccessTokenAsync(sessionId, cancellationToken);
        if (token is null) throw new SessionExpiredException();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}
