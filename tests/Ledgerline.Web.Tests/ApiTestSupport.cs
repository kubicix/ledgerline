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

    public IReadOnlyList<RecordedRequest> To(HttpMethod method, string path) =>
        Requests.Where(request => request.Method == method && request.PathAndQuery == path).ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? string.Join(",", keys) : null, body);
        lock (requests) requests.Add(recorded);
        var route = Route(recorded.Method, recorded.PathAndQuery);
        if (!script.TryGetValue(route, out var responses)) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        int index;
        lock (used)
        {
            used.TryGetValue(route, out index);
            used[route] = index + 1;
        }
        return responses[Math.Min(index, responses.Count - 1)]();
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
