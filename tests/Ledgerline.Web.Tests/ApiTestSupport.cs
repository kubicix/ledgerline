using System.Net;
using System.Security.Claims;
using System.Text;
using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Components.Authorization;

namespace Ledgerline.Web.Tests;

/// <summary>What the stub gateway saw: enough to assert the route, the headers and the JSON body.</summary>
internal sealed record RecordedRequest(HttpMethod Method, string PathAndQuery, string? Authorization, string? IdempotencyKey, string? Body);

/// <summary>
/// The gateway for tests, as the primary <see cref="HttpMessageHandler"/>. Responses are scripted per route in the
/// order they are used; the last one of a route repeats. A route without a script answers 500 and is recorded.
/// </summary>
internal sealed class StubGateway : HttpMessageHandler
{
    private readonly Dictionary<string, List<Func<HttpResponseMessage>>> script = [];
    private readonly Dictionary<string, int> used = [];
    private readonly Dictionary<string, Task[]> holds = [];
    private readonly Dictionary<string, int> held = [];
    private readonly Dictionary<string, int> returned = [];
    private readonly List<RecordedRequest> requests = [];

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (requests) return requests.ToArray();
        }
    }

    public StubGateway On(HttpMethod method, string path, params Func<HttpResponseMessage>[] responses)
    {
        script[Route(method, path)] = [.. responses];
        return this;
    }

    public StubGateway OnGet(string path, params Func<HttpResponseMessage>[] responses) => On(HttpMethod.Get, path, responses);

    public StubGateway OnPost(string path, params Func<HttpResponseMessage>[] responses) => On(HttpMethod.Post, path, responses);

    /// <summary>
    /// Holds the answers of a route: the n-th request waits for the n-th task (the last task serves every later request),
    /// and every request is recorded at once. For tests of calls that overlap; pass <see cref="Task.CompletedTask"/> for a request that must not wait.
    /// </summary>
    public StubGateway Hold(HttpMethod method, string path, params Task[] untilByRequest)
    {
        holds[Route(method, path)] = untilByRequest;
        return this;
    }

    /// <summary>How many answers of a route have been handed back to the caller so far.</summary>
    public int Returned(HttpMethod method, string path)
    {
        lock (returned) return returned.GetValueOrDefault(Route(method, path));
    }

    public IReadOnlyList<RecordedRequest> To(HttpMethod method, string path) =>
        Requests.Where(request => request.Method == method && request.PathAndQuery == path).ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? string.Join(",", keys) : null, body);
        lock (requests) requests.Add(recorded);
        var route = Route(recorded.Method, recorded.PathAndQuery);
        if (holds.TryGetValue(route, out var gates))
        {
            int position;
            lock (held)
            {
                held.TryGetValue(route, out position);
                held[route] = position + 1;
            }
            await gates[Math.Min(position, gates.Length - 1)].WaitAsync(cancellationToken);
        }
        if (!script.TryGetValue(route, out var responses)) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        int index;
        lock (used)
        {
            used.TryGetValue(route, out index);
            used[route] = index + 1;
        }
        var response = responses[Math.Min(index, responses.Count - 1)]();
        lock (returned) returned[route] = returned.GetValueOrDefault(route) + 1;
        return response;
    }

    private static string Route(HttpMethod method, string path) => method.Method + " " + path;

    public static Func<HttpResponseMessage> Json(HttpStatusCode status, string body) =>
        () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static Func<HttpResponseMessage> Problem(HttpStatusCode status, string body) =>
        () => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/problem+json") };

    public static Func<HttpResponseMessage> Status(HttpStatusCode status) => () => new HttpResponseMessage(status);

    public static Func<HttpResponseMessage> Throw(Exception error) => () => throw error;

    public static string AccountJson(string id, string currency, long balanceMinor, long heldMinor = 0, string type = "CustomerWallet") =>
        $$"""
        {"id":"{{id}}","ownerId":"8f14e45f-ceea-467f-a9d1-3a1b2c3d4e5f","type":"{{type}}","currency":"{{currency}}","status":"Active",
         "balanceMinor":{{balanceMinor}},"heldMinor":{{heldMinor}},"version":1,"openedAt":"2026-11-13T10:15:30Z"}
        """;

    public static string PaymentJson(string id, string status, long amountMinor = 1250, string currency = "TRY", string kind = "TopUp",
        string? sourceId = null, string destinationId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90", string? failureReason = null) =>
        $$"""
        {"id":"{{id}}","kind":"{{kind}}","status":"{{status}}","amountMinor":{{amountMinor}},"currency":"{{currency}}",
         "sourceAccountId":{{(sourceId is null ? "null" : "\"" + sourceId + "\"")}},"destinationAccountId":"{{destinationId}}",
         "captureMode":null,"capturedMinor":0,"refundedMinor":0,
         "failureReason":{{(failureReason is null ? "null" : "\"" + failureReason + "\"")}},
         "authorizationExpiresAt":null,"reconciledAt":null,"createdAt":"2026-11-13T10:15:30Z","updatedAt":"2026-11-13T10:15:31Z",
         "timeline":[{"step":"RiskCheck","outcome":"Succeeded","at":"2026-11-13T10:15:30.400Z"}]}
        """;

    public const string CustomerWalletId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90";
    public const string MerchantWalletId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e80";

    /// <summary>A merchant payment as the API returns it. <paramref name="timeline"/> entries are written in the order given.</summary>
    public static string MerchantPaymentJson(string id, string status, long amountMinor = 10000, long capturedMinor = 0, long refundedMinor = 0,
        string captureMode = "Manual", string? failureReason = null, string? authorizationExpiresAt = null, string? reconciledAt = null,
        string createdAt = "2026-11-13T10:15:30Z", params (string Step, string Outcome, string At)[] timeline) =>
        $$"""
        {"id":"{{id}}","kind":"MerchantPayment","status":"{{status}}","amountMinor":{{amountMinor}},"currency":"TRY",
         "sourceAccountId":"{{CustomerWalletId}}","destinationAccountId":"{{MerchantWalletId}}",
         "captureMode":"{{captureMode}}","capturedMinor":{{capturedMinor}},"refundedMinor":{{refundedMinor}},
         "failureReason":{{Quoted(failureReason)}},"authorizationExpiresAt":{{Quoted(authorizationExpiresAt)}},"reconciledAt":{{Quoted(reconciledAt)}},
         "createdAt":"{{createdAt}}","updatedAt":"2026-11-13T10:15:31Z",
         "timeline":[{{TimelineJson(timeline)}}]}
        """;

    public static string RefundJson(string id, string paymentId, long amountMinor, string status, string? failureReason = null) =>
        $$"""{"id":"{{id}}","paymentId":"{{paymentId}}","amountMinor":{{amountMinor}},"status":"{{status}}","failureReason":{{Quoted(failureReason)}},"createdAt":"2026-11-13T12:00:00Z"}""";

    /// <summary>The <c>Page&lt;T&gt;</c> envelope of the list endpoints: <c>{ "items": [...], "nextCursor": ... }</c>.</summary>
    public static string PageJson(string? nextCursor, params string[] items) =>
        $$"""{"items":[{{string.Join(",", items)}}],"nextCursor":{{Quoted(nextCursor)}}}""";

    /// <summary>One statement line as <c>GET /api/accounts/{id}/entries</c> returns it.</summary>
    public static string EntryJson(string entryId, string entryType, string direction, long amountMinor, long balanceAfterMinor,
        string postedAt = "2026-11-13T10:16:02Z", string paymentId = "0193a7f2-5a00-7000-8000-000000000001") =>
        $$"""{"journalEntryId":"{{entryId}}","entryType":"{{entryType}}","direction":"{{direction}}","amountMinor":{{amountMinor}},"currency":"TRY","balanceAfterMinor":{{balanceAfterMinor}},"paymentId":"{{paymentId}}","postedAt":"{{postedAt}}"}""";

    public static string NotificationJson(string id, string template, string status, string subject, string createdAt = "2026-11-13T10:15:32Z",
        string? sentAt = null, string? paymentId = "0193a7f2-5a00-7000-8000-000000000001") =>
        $$"""{"id":"{{id}}","template":"{{template}}","paymentId":{{Quoted(paymentId)}},"status":"{{status}}","subject":"{{subject}}","createdAt":"{{createdAt}}","sentAt":{{Quoted(sentAt)}}}""";

    /// <summary>A risk rule as <c>GET /api/risk/rules</c> returns it. Parameters that do not apply to the code are null, as the API gives them.</summary>
    public static string RuleJson(string id, string code, string? currency = null, long? thresholdMinor = null, int? maxCount = null,
        int? windowSeconds = null, bool enabled = true, string? kind = null) =>
        $$"""{"id":"{{id}}","code":"{{code}}","kind":{{Quoted(kind)}},"currency":{{Quoted(currency)}},"thresholdMinor":{{Number(thresholdMinor)}},"maxCount":{{Number(maxCount)}},"windowSeconds":{{Number(windowSeconds)}},"enabled":{{(enabled ? "true" : "false")}}}""";

    public static string RunJson(string businessDate, string status = "Completed", int matched = 0, int mismatched = 0, bool inputsIncomplete = false, string? error = null) =>
        $$"""{"runId":"0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7f01","businessDate":"{{businessDate}}","status":"{{status}}","matched":{{matched}},"mismatched":{{mismatched}},"inputsIncomplete":{{(inputsIncomplete ? "true" : "false")}},"error":{{Quoted(error)}},"startedAt":"2026-11-14T01:00:00Z","completedAt":"2026-11-14T01:00:05Z"}""";

    public static string ItemJson(string code, string reference, long? bankAmountMinor = null, long? ledgerAmountMinor = null, string? currency = "TRY") =>
        $$"""{"code":"{{code}}","reference":"{{reference}}","bankAmountMinor":{{Number(bankAmountMinor)}},"ledgerAmountMinor":{{Number(ledgerAmountMinor)}},"currency":{{Quoted(currency)}}}""";

    private static string Number(long? value) => value is null ? "null" : value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string TimelineJson((string Step, string Outcome, string At)[] timeline) => string.Join(",",
        timeline.Select(entry => "{\"step\":\"" + entry.Step + "\",\"outcome\":\"" + entry.Outcome + "\",\"at\":\"" + entry.At + "\"}"));

    private static string Quoted(string? value) => value is null ? "null" : "\"" + value + "\"";
}

/// <summary>A token provider that knows a fixed token per session and records which sessions were asked.</summary>
internal sealed class FakeTokenProvider(Func<string, string?> tokenOf) : IUserTokenProvider
{
    private readonly List<string> asked = [];

    public IReadOnlyList<string> Asked
    {
        get
        {
            lock (asked) return asked.ToArray();
        }
    }

    public ValueTask<string?> GetAccessTokenAsync(string sessionId, CancellationToken ct)
    {
        lock (asked) asked.Add(sessionId);
        return ValueTask.FromResult(tokenOf(sessionId));
    }
}

/// <summary>Stands in for the circuit's AuthenticationStateProvider: a user with an optional <c>sid</c> claim.</summary>
internal sealed class StubAuthentication : AuthenticationStateProvider
{
    public string? Sid { get; set; }

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var claims = new List<Claim> { new(AuthClaims.Name, "alice") };
        if (Sid is not null) claims.Add(new Claim(AuthClaims.SessionId, Sid));
        return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "test", AuthClaims.Name, AuthClaims.Roles))));
    }
}
