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


/// <summary>
/// A clock that only moves when a test says so. It owns the timers made by <c>Task.Delay(..., TimeProvider, ...)</c>, so
/// polling code never waits real time. Advance one step at a time and wait for the next timer in between
/// (<see cref="TickAsync"/>): the code under test registers its next timer only after its HTTP call has finished.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private static readonly DateTimeOffset Start = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    private readonly object gate = new();
    private readonly List<ManualTimer> timers = [];
    private long ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp()
    {
        lock (gate) return ticks;
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (gate) return Start.AddTicks(ticks);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Timers that are armed and have not fired yet.</summary>
    public int PendingTimers
    {
        get
        {
            lock (gate) return timers.Count;
        }
    }

    /// <summary>Moves the clock and fires the timers that fall due, in order. A callback runs outside the lock.</summary>
    public void Advance(TimeSpan by)
    {
        long target;
        lock (gate) target = ticks + by.Ticks;
        while (true)
        {
            ManualTimer next;
            lock (gate)
            {
                var due = timers.OrderBy(timer => timer.Due).FirstOrDefault(timer => timer.Due <= target);
                if (due is null)
                {
                    ticks = target;
                    return;
                }

                next = due;
                ticks = Math.Max(ticks, next.Due);
                timers.Remove(next);
                if (next.Period > 0)
                {
                    next.Due = ticks + next.Period;
                    timers.Add(next);
                }
            }

            next.Fire();
        }
    }

    /// <summary>Waits until some code has armed a timer (a yield loop, not a sleep), then moves the clock by <paramref name="by"/>.</summary>
    public async Task TickAsync(TimeSpan by)
    {
        await WaitUntilArmedAsync();
        Advance(by);
    }

    public Task WaitUntilArmedAsync() => WaitUntilAsync(() => PendingTimers > 0, "No timer was armed.");

    /// <summary>Waits (yielding, never sleeping) until <paramref name="condition"/> holds; a guard turns a hang into a failure.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        var started = global::System.Diagnostics.Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (global::System.Diagnostics.Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(10)) throw new TimeoutException(failure);
            await Task.Yield();
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public long Due { get; set; }

        public long Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner.gate)
            {
                owner.timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                Due = owner.ticks + dueTime.Ticks;
                Period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
                owner.timers.Add(this);
                return true;
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner.gate) owner.timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
