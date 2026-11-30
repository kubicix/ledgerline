using System.Net;
using Ledgerline.Web.Api;

namespace Ledgerline.Web.Tests;

public class AccessTokenHandlerTests
{
    [Fact]
    public async Task Bearer_token_of_the_session_in_the_request_options_is_sent()
    {
        var gateway = new StubGateway().OnGet("/ping", StubGateway.Status(HttpStatusCode.OK));
        var tokens = new FakeTokenProvider(session => "access-of-" + session);
        using var invoker = Invoker(gateway, tokens);
        using var request = Request("sid-7");

        using var response = await invoker.SendAsync(request, CancellationToken.None);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        gateway.Requests.ShouldHaveSingleItem().Authorization.ShouldBe("Bearer access-of-sid-7");
        tokens.Asked.ShouldBe(["sid-7"]);
    }

    [Fact]
    public async Task Existing_authorization_header_is_replaced_by_the_session_token()
    {
        var gateway = new StubGateway().OnGet("/ping", StubGateway.Status(HttpStatusCode.OK));
        using var invoker = Invoker(gateway, new FakeTokenProvider(_ => "from-session"));
        using var request = Request("sid-7");
        request.Headers.Authorization = new("Bearer", "from-caller");

        using var response = await invoker.SendAsync(request, CancellationToken.None);

        gateway.Requests.ShouldHaveSingleItem().Authorization.ShouldBe("Bearer from-session");
    }

    [Fact]
    public async Task No_token_for_the_session_sends_nothing_and_throws_session_expired()
    {
        var gateway = new StubGateway().OnGet("/ping", StubGateway.Status(HttpStatusCode.OK));
        using var invoker = Invoker(gateway, new FakeTokenProvider(_ => null));
        using var request = Request("sid-7");

        await Should.ThrowAsync<SessionExpiredException>(() => invoker.SendAsync(request, CancellationToken.None));

        gateway.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Request_without_a_session_id_sends_nothing_and_never_asks_the_provider()
    {
        var gateway = new StubGateway().OnGet("/ping", StubGateway.Status(HttpStatusCode.OK));
        var tokens = new FakeTokenProvider(_ => "access");
        using var invoker = Invoker(gateway, tokens);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://gateway.test/ping");

        await Should.ThrowAsync<SessionExpiredException>(() => invoker.SendAsync(request, CancellationToken.None));

        gateway.Requests.ShouldBeEmpty();
        tokens.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task Empty_session_id_is_the_same_as_none()
    {
        var gateway = new StubGateway().OnGet("/ping", StubGateway.Status(HttpStatusCode.OK));
        using var invoker = Invoker(gateway, new FakeTokenProvider(_ => "access"));
        using var request = Request("");

        await Should.ThrowAsync<SessionExpiredException>(() => invoker.SendAsync(request, CancellationToken.None));

        gateway.Requests.ShouldBeEmpty();
    }

    private static HttpMessageInvoker Invoker(StubGateway gateway, FakeTokenProvider tokens) =>
        new(new AccessTokenHandler(tokens) { InnerHandler = gateway });

    private static HttpRequestMessage Request(string sessionId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "http://gateway.test/ping");
        request.Options.Set(AccessTokenHandler.SessionIdKey, sessionId);
        return request;
    }
}
