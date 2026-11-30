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

    private static UserTokenProvider CreateProvider(ITokenStore store, StubTokenEndpoint endpoint)
    {
        var services = new ServiceCollection();
        services.AddAuthentication().AddOpenIdConnect(options =>
        {
            options.ClientId = "ledgerline-web";
            options.Configuration = new OpenIdConnectConfiguration { TokenEndpoint = "http://keycloak.test/token" };
        });
        services.AddHttpClient(UserTokenProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => endpoint);
        var provider = services.BuildServiceProvider();
        return new UserTokenProvider(store, new FixedTime(Now), provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>(), NullLogger<UserTokenProvider>.Instance);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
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
