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
/// Errors: <see cref="SessionExpiredException"/> (no session or no token) and <see cref="ApiProblemException"/> (any error
/// answer, a 401 among them, a success answer whose body cannot be read, or an unreachable gateway).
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

    /// <summary><c>POST /api/topups</c>: starts a top-up and returns the payment (usually <c>Processing</c>).</summary>
    public Task<Payment> CreateTopUpAsync(TopUpRequest request, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync<Payment>(HttpMethod.Post, "api/topups", request, idempotencyKey, ct);

    /// <summary><c>POST /api/transfers</c>: starts a transfer between two wallets and returns the payment.</summary>
    public Task<Payment> CreateTransferAsync(TransferRequest request, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync<Payment>(HttpMethod.Post, "api/transfers", request, idempotencyKey, ct);

    /// <summary><c>GET /api/payments/{id}</c>: the payment as it is now.</summary>
    public Task<Payment> GetPaymentAsync(Guid paymentId, CancellationToken ct = default) =>
        SendAsync<Payment>(HttpMethod.Get, $"api/payments/{paymentId}", null, null, ct);

    /// <summary><c>POST /api/payments</c>: a customer pays a merchant wallet. The payment starts <c>Processing</c>.</summary>
    public Task<Payment> CreatePaymentAsync(CreatePaymentRequest request, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync<Payment>(HttpMethod.Post, "api/payments", request, idempotencyKey, ct);

    /// <summary>
    /// <c>POST /api/payments/{id}/capture</c>. <paramref name="amountMinor"/> null captures in full and sends no body
    /// (the API's default); a value sends <c>{ "amountMinor" }</c> for a partial capture.
    /// </summary>
    public Task<Payment> CapturePaymentAsync(Guid paymentId, long? amountMinor, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync<Payment>(HttpMethod.Post, $"api/payments/{paymentId}/capture",
            amountMinor is { } amount ? new CapturePaymentRequest(amount) : null, idempotencyKey, ct);

    /// <summary><c>POST /api/payments/{id}/void</c>: releases an authorized payment. No body.</summary>
    public Task<Payment> VoidPaymentAsync(Guid paymentId, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync<Payment>(HttpMethod.Post, $"api/payments/{paymentId}/void", null, idempotencyKey, ct);

    /// <summary><c>POST /api/payments/{id}/refunds</c>: starts a refund; it is <c>Processing</c> until the bank and ledger finish.</summary>
    public Task<Refund> CreateRefundAsync(Guid paymentId, long amountMinor, string idempotencyKey, CancellationToken ct = default) =>
        SendAsync<Refund>(HttpMethod.Post, $"api/payments/{paymentId}/refunds", new CreateRefundRequest(amountMinor), idempotencyKey, ct);

    /// <summary><c>GET /api/payments?accountId=&amp;cursor=</c>: one page of the payments of an account, newest first, as the API returns them.</summary>
    public Task<Page<Payment>> ListPaymentsAsync(Guid accountId, string? cursor = null, CancellationToken ct = default) =>
        SendAsync<Page<Payment>>(HttpMethod.Get, $"api/payments?accountId={accountId}{CursorQuery("&", cursor)}", null, null, ct);

    /// <summary><c>GET /api/payments/{id}/refunds</c>: one page of the refunds of a payment, newest first.</summary>
    public Task<Page<Refund>> ListRefundsAsync(Guid paymentId, string? cursor = null, CancellationToken ct = default) =>
        SendAsync<Page<Refund>>(HttpMethod.Get, $"api/payments/{paymentId}/refunds{CursorQuery("?", cursor)}", null, null, ct);

    private static string CursorQuery(string separator, string? cursor) =>
        string.IsNullOrEmpty(cursor) ? "" : separator + "cursor=" + Uri.EscapeDataString(cursor);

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
            if (!response.IsSuccessStatusCode) throw await ApiProblemException.FromResponseAsync(response, ct);
            return await ReadBodyAsync<T>(response, ct);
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

    /// <summary>Reads a success body. An empty body, bad JSON or a body that is not JSON gives a generic problem (the body text is never shown).</summary>
    private static async Task<T> ReadBodyAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw ApiProblemException.Generic((int)response.StatusCode);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            throw ApiProblemException.Generic((int)response.StatusCode);
        }
    }
}
