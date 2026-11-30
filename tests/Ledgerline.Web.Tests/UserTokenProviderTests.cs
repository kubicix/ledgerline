using System.Net;
using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Ledgerline.Web.Tests;

public class UserTokenProviderTests
{
    private const string Session = "session-1";
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Valid_access_token_is_returned_without_a_refresh()
    {
        var endpoint = new StubTokenEndpoint();
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now.AddSeconds(31)));

        var token = await CreateProvider(store, endpoint).GetAccessTokenAsync(Session, CancellationToken.None);

        token.ShouldBe("access-1");
        endpoint.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Unknown_session_returns_null()
    {
        var token = await CreateProvider(new InMemoryTokenStore(), new StubTokenEndpoint()).GetAccessTokenAsync(Session, CancellationToken.None);

        token.ShouldBeNull();
    }

    [Fact]
    public async Task Expiring_access_token_is_refreshed_once_for_concurrent_callers()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new StubTokenEndpoint(async _ =>
        {
            await release.Task;
            return Json("""{"access_token":"access-2","refresh_token":"refresh-2","expires_in":300}""");
        });
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now.AddSeconds(29)));
        var provider = CreateProvider(store, endpoint);

        var calls = Enumerable.Range(0, 5).Select(_ => provider.GetAccessTokenAsync(Session, CancellationToken.None).AsTask()).ToArray();
        release.SetResult();
        var tokens = await Task.WhenAll(calls);

        tokens.ShouldAllBe(token => token == "access-2");
        endpoint.Calls.ShouldBe(1);
        endpoint.LastForm.ShouldBe(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "ledgerline-web", ["refresh_token"] = "refresh-1"
        }, ignoreOrder: true);
        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(new UserTokens("access-2", "refresh-2", Now.AddSeconds(300)));
    }

    [Fact]
    public async Task Failed_refresh_returns_null_and_removes_the_session()
    {
        var endpoint = new StubTokenEndpoint(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now.AddSeconds(-1)));

        var token = await CreateProvider(store, endpoint).GetAccessTokenAsync(Session, CancellationToken.None);

        token.ShouldBeNull();
        endpoint.Calls.ShouldBe(1);
        store.TryGet(Session, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Cancelled_lock_holder_does_not_let_waiters_resend_the_refresh_token()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new StubTokenEndpoint(async cancellationToken =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return Json("""{"access_token":"access-2","refresh_token":"refresh-2","expires_in":300}""");
        });
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now));
        var provider = CreateProvider(store, endpoint);
        using var holderAborted = new CancellationTokenSource();

        var holder = provider.GetAccessTokenAsync(Session, holderAborted.Token).AsTask();
        await entered.Task;
        var waiters = Enumerable.Range(0, 3).Select(_ => provider.GetAccessTokenAsync(Session, CancellationToken.None).AsTask()).ToArray();
        await holderAborted.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(holder);
        release.SetResult();
        var tokens = await Task.WhenAll(waiters);

        tokens.ShouldAllBe(token => token == "access-2");
        endpoint.RefreshTokensSent.ShouldBe(["refresh-1"]);
    }

    [Fact]
    public async Task Failed_refresh_ends_the_session_so_the_cookie_tokens_cannot_seed_it_again()
    {
        var endpoint = new StubTokenEndpoint(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));
        var store = new InMemoryTokenStore();
        var cookieTokens = new UserTokens("access-1", "refresh-1", Now);
        store.Set(Session, cookieTokens);

        (await CreateProvider(store, endpoint).GetAccessTokenAsync(Session, CancellationToken.None)).ShouldBeNull();

        store.TrySeed(Session, cookieTokens).ShouldBeFalse();
        store.TryGet(Session, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Expired_token_without_refresh_token_returns_null_without_a_call()
    {
        var endpoint = new StubTokenEndpoint();
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", null, Now));

        var token = await CreateProvider(store, endpoint).GetAccessTokenAsync(Session, CancellationToken.None);

        token.ShouldBeNull();
        endpoint.Calls.ShouldBe(0);
        store.TryGet(Session, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Sign_in_after_logout_with_the_same_sid_is_usable()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now.AddMinutes(5)));
        store.Remove(Session);

        store.Set(Session, new UserTokens("access-2", "refresh-2", Now.AddMinutes(5)));

        (await CreateProvider(store, new StubTokenEndpoint()).GetAccessTokenAsync(Session, CancellationToken.None)).ShouldBe("access-2");
    }

    [Fact]
    public async Task Sign_in_after_a_failed_refresh_with_the_same_sid_is_usable()
    {
        var endpoint = new StubTokenEndpoint(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now));
        var provider = CreateProvider(store, endpoint);
        (await provider.GetAccessTokenAsync(Session, CancellationToken.None)).ShouldBeNull();

        store.Set(Session, new UserTokens("access-2", "refresh-2", Now.AddMinutes(5)));

        (await provider.GetAccessTokenAsync(Session, CancellationToken.None)).ShouldBe("access-2");
    }

    [Fact]
    public async Task Logout_during_a_refresh_discards_the_refreshed_tokens()
    {
        var (endpoint, entered, release) = GatedEndpoint();
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now));
        var provider = CreateProvider(store, endpoint);

        var calls = Enumerable.Range(0, 3).Select(_ => provider.GetAccessTokenAsync(Session, CancellationToken.None).AsTask()).ToArray();
        await entered.Task;
        store.Remove(Session);
        release.SetResult();

        (await Task.WhenAll(calls)).ShouldAllBe(token => token == null);
        store.TryGet(Session, out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Sign_in_during_a_refresh_keeps_the_sign_in_tokens()
    {
        var (endpoint, entered, release) = GatedEndpoint();
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now));
        var provider = CreateProvider(store, endpoint);
        var signIn = new UserTokens("access-3", "refresh-3", Now.AddMinutes(5));

        var call = provider.GetAccessTokenAsync(Session, CancellationToken.None).AsTask();
        await entered.Task;
        store.Set(Session, signIn);
        release.SetResult();

        (await call).ShouldBe("access-3");
        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(signIn);
    }

    [Fact]
    public async Task Failed_refresh_that_overlaps_a_new_sign_in_keeps_the_sign_in_tokens_and_the_session()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new StubTokenEndpoint(async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        var store = new InMemoryTokenStore();
        store.Set(Session, new UserTokens("access-1", "refresh-1", Now));
        var provider = CreateProvider(store, endpoint);
        var signIn = new UserTokens("access-3", "refresh-3", Now.AddMinutes(5));

        var call = provider.GetAccessTokenAsync(Session, CancellationToken.None).AsTask();
        await entered.Task;
        store.Set(Session, signIn);
        release.SetResult();

        (await call).ShouldBe("access-3");
        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(signIn);
        // Not ended: a refresh of the sign-in's tokens is still accepted.
        store.TryReplace(Session, signIn, new UserTokens("access-4", "refresh-4", Now.AddMinutes(10))).ShouldBeTrue();
    }

    [Fact]
    public async Task Refresh_that_times_out_returns_null_and_ends_the_session()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new StubTokenEndpoint(async cancellationToken =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        });
        var store = new InMemoryTokenStore();
        var cookieTokens = new UserTokens("access-1", "refresh-1", Now);
        store.Set(Session, cookieTokens);
        var time = new ManualTime(Now);

        var call = CreateProvider(store, endpoint, time).GetAccessTokenAsync(Session, CancellationToken.None).AsTask();
        await entered.Task;
        time.Advance(TimeSpan.FromSeconds(30));

        (await call).ShouldBeNull();
        store.TryGet(Session, out _).ShouldBeFalse();
        store.TrySeed(Session, cookieTokens).ShouldBeFalse();
    }

    private static (StubTokenEndpoint Endpoint, TaskCompletionSource Entered, TaskCompletionSource Release) GatedEndpoint()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpoint = new StubTokenEndpoint(async _ =>
        {
            entered.TrySetResult();
            await release.Task;
            return Json("""{"access_token":"access-2","refresh_token":"refresh-2","expires_in":300}""");
        });
        return (endpoint, entered, release);
    }

    private static UserTokenProvider CreateProvider(ITokenStore store, StubTokenEndpoint endpoint, ManualTime? time = null)
    {
        var services = new ServiceCollection();
        services.AddAuthentication().AddOpenIdConnect(options =>
        {
            options.ClientId = "ledgerline-web";
            options.Configuration = new OpenIdConnectConfiguration { TokenEndpoint = "http://keycloak.test/token" };
        });
        services.AddHttpClient(UserTokenProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => endpoint);
        var provider = services.BuildServiceProvider();
        return new UserTokenProvider(store, time ?? new ManualTime(Now), provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>(), NullLogger<UserTokenProvider>.Instance);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    /// <summary>Time stands still until <see cref="Advance"/>; timers fire only when advanced past their due time.</summary>
    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private readonly List<ManualTimer> timers = [];
        private DateTimeOffset now = start;

        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            lock (timers) timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            now += by;
            ManualTimer[] due;
            lock (timers) due = timers.Where(timer => timer.Due <= now).ToArray();
            foreach (var timer in due) timer.Fire();
        }

        private sealed class ManualTimer(ManualTime owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due { get; private set; } = DateTimeOffset.MaxValue;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : owner.now + dueTime;
                return true;
            }

            public void Fire()
            {
                Due = DateTimeOffset.MaxValue;
                callback(state);
            }

            public void Dispose() => Due = DateTimeOffset.MaxValue;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class StubTokenEndpoint(Func<CancellationToken, Task<HttpResponseMessage>>? respond = null) : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> refreshTokensSent = new();
        private int calls;

        public int Calls => calls;

        public IReadOnlyCollection<string> RefreshTokensSent => refreshTokensSent.ToArray();

        public Dictionary<string, string>? LastForm { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            request.RequestUri.ShouldBe(new Uri("http://keycloak.test/token"));
            var form = await request.Content!.ReadAsStringAsync(cancellationToken);
            LastForm = form.Split('&').Select(pair => pair.Split('=')).ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));
            refreshTokensSent.Enqueue(LastForm["refresh_token"]);
            return await (respond ?? throw new InvalidOperationException("No token call expected."))(cancellationToken);
        }
    }
}
