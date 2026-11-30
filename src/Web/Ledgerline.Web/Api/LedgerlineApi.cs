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

    /// <summary><c>GET /api/accounts/{id}/entries</c>: one page of statement lines, newest first, as the API returns them (its default page size).</summary>
    public Task<Page<AccountEntry>> ListEntriesAsync(Guid accountId, string? cursor = null, CancellationToken ct = default) =>
        SendAsync<Page<AccountEntry>>(HttpMethod.Get, $"api/accounts/{accountId}/entries{CursorQuery("?", cursor)}", null, null, ct);

    /// <summary><c>GET /api/notifications</c>: one page of the caller's own notifications, newest first.</summary>
    public Task<Page<Notification>> ListNotificationsAsync(string? cursor = null, CancellationToken ct = default) =>
        SendAsync<Page<Notification>>(HttpMethod.Get, $"api/notifications{CursorQuery("?", cursor)}", null, null, ct);

    /// <summary><c>GET /api/accounts/{id}</c>: any account for an admin.</summary>
    public Task<Account> GetAccountAsync(Guid accountId, CancellationToken ct = default) =>
        SendAsync<Account>(HttpMethod.Get, $"api/accounts/{accountId}", null, null, ct);

    /// <summary><c>POST /api/accounts/{id}/freeze</c> (admin, needs an Idempotency-Key, answers 204 without a body).</summary>
    public Task FreezeAccountAsync(Guid accountId, string idempotencyKey, CancellationToken ct = default) =>
        SendNoContentAsync(HttpMethod.Post, $"api/accounts/{accountId}/freeze", idempotencyKey, ct);

    /// <summary><c>POST /api/accounts/{id}/unfreeze</c> (admin, needs an Idempotency-Key, answers 204 without a body).</summary>
    public Task UnfreezeAccountAsync(Guid accountId, string idempotencyKey, CancellationToken ct = default) =>
        SendNoContentAsync(HttpMethod.Post, $"api/accounts/{accountId}/unfreeze", idempotencyKey, ct);

    /// <summary><c>GET /api/ledger/trial-balance</c> (admin).</summary>
    public Task<TrialBalance> GetTrialBalanceAsync(CancellationToken ct = default) =>
        SendAsync<TrialBalance>(HttpMethod.Get, "api/ledger/trial-balance", null, null, ct);

    /// <summary><c>GET /api/risk/rules</c> (admin): every rule; the API has no paging here.</summary>
    public async Task<IReadOnlyList<RiskRule>> ListRiskRulesAsync(CancellationToken ct = default) =>
        (await SendAsync<RiskRuleList>(HttpMethod.Get, "api/risk/rules", null, null, ct)).Items;

    /// <summary><c>PUT /api/risk/rules/{id}</c> (admin). A PUT, so it takes no Idempotency-Key. Answers the rule as saved.</summary>
    public Task<RiskRule> UpdateRiskRuleAsync(Guid ruleId, RiskRuleUpdate update, CancellationToken ct = default) =>
        SendAsync<RiskRule>(HttpMethod.Put, $"api/risk/rules/{ruleId}", update, null, ct);

    /// <summary><c>GET /api/reconciliation/runs</c> (admin, Phase 2): one page of runs, newest first. The gateway answers 503 when the service is not deployed.</summary>
    public Task<Page<ReconciliationRun>> ListReconciliationRunsAsync(string? cursor = null, CancellationToken ct = default) =>
        SendAsync<Page<ReconciliationRun>>(HttpMethod.Get, $"api/reconciliation/runs{CursorQuery("?", cursor)}", null, null, ct);

    /// <summary><c>POST /api/reconciliation/runs</c> (admin, Phase 2): starts or re-runs a date. No Idempotency-Key: the API is idempotent by business date.</summary>
    public Task<StartRunResponse> StartReconciliationRunAsync(string? businessDate, CancellationToken ct = default) =>
        SendAsync<StartRunResponse>(HttpMethod.Post, "api/reconciliation/runs", new StartRunRequest(businessDate), null, ct);

    /// <summary><c>GET /api/reconciliation/runs/{businessDate}</c> (admin, Phase 2).</summary>
    public Task<ReconciliationRun> GetReconciliationRunAsync(string businessDate, CancellationToken ct = default) =>
        SendAsync<ReconciliationRun>(HttpMethod.Get, $"api/reconciliation/runs/{Uri.EscapeDataString(businessDate)}", null, null, ct);

    /// <summary><c>GET /api/reconciliation/runs/{businessDate}/items</c> (admin, Phase 2): the mismatches as a plain list (no paging, no cursor).</summary>
    public Task<IReadOnlyList<MismatchItem>> ListMismatchItemsAsync(string businessDate, CancellationToken ct = default) =>
        SendAsync<IReadOnlyList<MismatchItem>>(HttpMethod.Get, $"api/reconciliation/runs/{Uri.EscapeDataString(businessDate)}/items", null, null, ct);

    private static string CursorQuery(string separator, string? cursor) =>
        string.IsNullOrEmpty(cursor) ? "" : separator + "cursor=" + Uri.EscapeDataString(cursor);

    private Task<T> SendAsync<T>(HttpMethod method, string path, object? body, string? idempotencyKey, CancellationToken ct) =>
        ExecuteAsync(method, path, body, idempotencyKey, ReadBodyAsync<T>, ct);

    /// <summary>For the 204 answers (freeze, unfreeze): no body is read.</summary>
    private async Task SendNoContentAsync(HttpMethod method, string path, string idempotencyKey, CancellationToken ct) =>
        await ExecuteAsync<object?>(method, path, null, idempotencyKey, (_, _) => Task.FromResult<object?>(null), ct);

    private async Task<T> ExecuteAsync<T>(HttpMethod method, string path, object? body, string? idempotencyKey,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct)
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
            return await read(response, ct);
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
