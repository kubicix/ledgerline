using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Components.Authorization;

namespace Ledgerline.Web.Api;

/// <summary>
/// Typed client for the gateway. Created per circuit (a typed client is built from the requesting scope), so the
/// injected <see cref="AuthenticationStateProvider"/> is the circuit's. Every request carries the user's session id
/// (the <c>sid</c> claim) in its options; <see cref="AccessTokenHandler"/> turns it into the bearer token. There is
/// no automatic retry: a retry is the user acting again, with the same Idempotency-Key (<see cref="IdempotentAction"/>).
/// Errors: <see cref="SessionExpiredException"/> (no session, no token, or 401) and <see cref="ApiProblemException"/>
/// (any other error answer, or an unreachable gateway).
/// </summary>
public sealed class LedgerlineApi(HttpClient http, AuthenticationStateProvider authentication)
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary><c>GET /api/accounts</c>: the caller's accounts.</summary>
    public async Task<IReadOnlyList<Account>> ListAccountsAsync(CancellationToken ct = default) =>
        await SendAsync<List<Account>>(HttpMethod.Get, "api/accounts", null, null, ct);

    /// <summary><c>POST /api/accounts</c>: opens a wallet. <paramref name="idempotencyKey"/> comes from an <see cref="IdempotentAction"/>.</summary>
    public Task<Account> OpenAccountAsync(OpenAccountRequest request, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Post, "api/accounts", request, idempotencyKey, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, string? idempotencyKey, CancellationToken ct)
    {
        var state = await authentication.GetAuthenticationStateAsync();
        if (state.User.FindFirst(AuthClaims.SessionId)?.Value is not { Length: > 0 } sessionId) throw new SessionExpiredException();
        using var request = new HttpRequestMessage(method, path);
        request.Options.Set(AccessTokenHandler.SessionIdKey, sessionId);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        if (idempotencyKey is not null) request.Headers.Add(IdempotencyKeyHeader, idempotencyKey);
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) throw new SessionExpiredException();
            if (!response.IsSuccessStatusCode) throw await ApiProblemException.FromResponseAsync(response, ct);
            return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw ApiProblemException.Generic((int)response.StatusCode);
        }
        catch (HttpRequestException)
        {
            throw ApiProblemException.Unreachable();
        }
        // HttpClient reports its own timeout as a cancellation; the caller's cancellation is not a problem to show.
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw ApiProblemException.Unreachable();
        }
    }
}
