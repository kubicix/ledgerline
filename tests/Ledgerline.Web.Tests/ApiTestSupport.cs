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
