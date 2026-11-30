using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace Ledgerline.Web.Auth;

/// <summary>
/// Singleton. Refreshes with the stored refresh token against the token endpoint from the OIDC discovery document
/// (public client: <c>client_id</c>, no secret). Refreshes of one session are serialized so a refresh token is never
/// sent twice. A refresh is not tied to any caller's cancellation and is limited to 30 s. A failed refresh ends the
/// session (<see cref="ITokenStore.TryEnd"/>, only while the store still holds the tokens it started from) and is not retried.
/// </summary>
public sealed partial class UserTokenProvider(
    ITokenStore store,
    TimeProvider time,
    IHttpClientFactory httpClients,
    IOptionsMonitor<OpenIdConnectOptions> oidc,
    ILogger<UserTokenProvider> logger) : IUserTokenProvider
{
    /// <summary>Named HttpClient for the Keycloak backchannel.</summary>
    public const string HttpClientName = "keycloak";

    private static readonly TimeSpan MinimumLifetime = TimeSpan.FromSeconds(30);

    // Bounds how long one session's gate is held; the HttpClient default would be 100 s.
    private static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(30);

    // Striped locks: one session always maps to the same lock, and the number of locks stays fixed.
    private readonly SemaphoreSlim[] locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async ValueTask<string?> GetAccessTokenAsync(string sessionId, CancellationToken ct)
    {
        if (!store.TryGet(sessionId, out var tokens)) return null;
        if (IsUsable(tokens)) return tokens.AccessToken;
        var gate = locks[(uint)StringComparer.Ordinal.GetHashCode(sessionId) % (uint)locks.Length];
        await gate.WaitAsync(ct);
        // From here the gate belongs to the refresh, which runs to completion and stores its result even when this
        // caller is cancelled; ct only ends this caller's wait for it.
        return await RefreshHoldingGateAsync(sessionId, gate).WaitAsync(ct);
    }

    private async Task<string?> RefreshHoldingGateAsync(string sessionId, SemaphoreSlim gate)
    {
        try
        {
            // Another caller may have refreshed, or failed to, while this one waited.
            if (!store.TryGet(sessionId, out var tokens)) return null;
            if (IsUsable(tokens)) return tokens.AccessToken;
            using var timeout = new CancellationTokenSource(RefreshTimeout, time);
            var refreshed = tokens.RefreshToken is null ? null : await RefreshAsync(tokens.RefreshToken, timeout.Token);
            if (refreshed is null)
            {
                if (store.TryEnd(sessionId, tokens)) return null;
            }
            else if (store.TryReplace(sessionId, tokens, refreshed)) return refreshed.AccessToken;
            // A logout or a new sign-in landed during the refresh: never hand out tokens the store refused, and a failed
            // refresh does not end the session of a new sign-in.
            return store.TryGet(sessionId, out var current) && IsUsable(current) ? current.AccessToken : null;
        }
        finally
        {
            gate.Release();
        }
    }

    private bool IsUsable(UserTokens tokens) => tokens.ExpiresAt - time.GetUtcNow() >= MinimumLifetime;

    /// <param name="ct">The refresh timeout only, never a caller's token, so a cancellation here is a failed refresh.</param>
    private async Task<UserTokens?> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        try
        {
            var options = oidc.Get(OpenIdConnectDefaults.AuthenticationScheme);
            var configuration = await options.ConfigurationManager!.GetConfigurationAsync(ct);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = options.ClientId!, ["refresh_token"] = refreshToken
            });
            using var response = await httpClients.CreateClient(HttpClientName).PostAsync(new Uri(configuration.TokenEndpoint), form, ct);
            if (!response.IsSuccessStatusCode)
            {
                LogRefreshRejected(logger, (int)response.StatusCode);
                return null;
            }
            var body = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
            if (string.IsNullOrEmpty(body?.AccessToken)) return null;
            return new UserTokens(body.AccessToken, body.RefreshToken ?? refreshToken, time.GetUtcNow().AddSeconds(body.ExpiresIn));
        }
        // Any failure is a failed refresh, so a refresh whose caller stopped waiting never leaves a faulted task behind.
        catch (Exception error)
        {
            LogRefreshFailed(logger, error.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "Token refresh was rejected with status {Status}; the user has to log in again.")]
    private static partial void LogRefreshRejected(ILogger logger, int status);

    [LoggerMessage(2, LogLevel.Warning, "Token refresh failed with {Error}; the user has to log in again.")]
    private static partial void LogRefreshFailed(ILogger logger, string error);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
