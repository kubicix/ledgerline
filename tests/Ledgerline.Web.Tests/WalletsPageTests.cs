using System.Net;
using System.Text.RegularExpressions;
using Bunit;
using Ledgerline.Web.Api;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;

namespace Ledgerline.Web.Tests;

public partial class WalletsPageTests
{
    private const string FirstId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90";
    private const string SecondId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e91";

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ValidKey();

    [Fact]
    public void Wallets_page_lists_accounts_with_formatted_balances()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" +
            StubGateway.AccountJson(FirstId, "TRY", 12345, 500) + "," + StubGateway.AccountJson(SecondId, "EUR", -5, 0) + "]"));
        using var context = CreateContext(gateway);

        var page = context.Render<Wallets>();

        page.WaitForAssertion(() => page.FindAll("[data-testid='wallet-row']").Count.ShouldBe(2));
        var rows = page.FindAll("[data-testid='wallet-row']");
        rows[0].QuerySelector("[data-testid='wallet-balance']")!.TextContent.ShouldBe("123.45 TRY");
        rows[0].QuerySelector("[data-testid='wallet-held']")!.TextContent.ShouldBe("5.00 TRY");
        rows[0].QuerySelector("[data-testid='wallet-type']")!.TextContent.ShouldBe("CustomerWallet");
        rows[0].QuerySelector("[data-testid='wallet-id']")!.TextContent.ShouldBe(FirstId);
        rows[1].QuerySelector("[data-testid='wallet-balance']")!.TextContent.ShouldBe("-0.05 EUR");
        rows[1].QuerySelector("[data-testid='wallet-held']")!.TextContent.ShouldBe("0.00 EUR");
        gateway.Requests.ShouldHaveSingleItem().Authorization.ShouldBe("Bearer access-of-sid-1");
    }

    [Fact]
    public void Wallets_page_without_accounts_says_so()
    {
        using var context = CreateContext(new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]")));

        var page = context.Render<Wallets>();

        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']").TextContent.ShouldContain("no wallets"));
        page.FindAll("[data-testid='wallet-row']").ShouldBeEmpty();
    }

    [Fact]
    public void Open_wallet_calls_api_with_idempotency_key()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"),
                StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(FirstId, "EUR", 0) + "]"))
            .OnPost("/api/accounts", StubGateway.Json(HttpStatusCode.Created, StubGateway.AccountJson(FirstId, "EUR", 0)));
        using var context = CreateContext(gateway);
        var page = context.Render<Wallets>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']"));

        page.Find("select[name='currency']").Change("EUR");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.FindAll("[data-testid='wallet-row']").Count.ShouldBe(1));
        var post = gateway.To(HttpMethod.Post, "/api/accounts").ShouldHaveSingleItem();
        post.Body.ShouldBe("""{"type":"CustomerWallet","currency":"EUR"}""");
        post.IdempotencyKey.ShouldNotBeNull();
        ValidKey().IsMatch(post.IdempotencyKey).ShouldBeTrue(post.IdempotencyKey);
        post.Authorization.ShouldBe("Bearer access-of-sid-1");
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
    }

    [Fact]
    public void Open_wallet_defaults_to_a_merchant_wallet_for_a_merchant()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"))
            .OnPost("/api/accounts", StubGateway.Json(HttpStatusCode.Created, StubGateway.AccountJson(FirstId, "TRY", 0, 0, "MerchantWallet")));
        using var context = CreateContext(gateway, roles: ["merchant"]);
        var page = context.Render<Wallets>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']"));

        page.Find("form").Submit();

        page.WaitForAssertion(() => gateway.To(HttpMethod.Post, "/api/accounts").Count.ShouldBe(1));
        gateway.To(HttpMethod.Post, "/api/accounts")[0].Body.ShouldBe("""{"type":"MerchantWallet","currency":"TRY"}""");
    }

    [Fact]
    public void Retry_of_same_action_reuses_idempotency_key()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"),
                StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(FirstId, "TRY", 0) + "]"),
                StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(FirstId, "TRY", 0) + "," + StubGateway.AccountJson(SecondId, "EUR", 0) + "]"))
            .OnPost("/api/accounts",
                StubGateway.Status(HttpStatusCode.ServiceUnavailable),
                StubGateway.Json(HttpStatusCode.Created, StubGateway.AccountJson(FirstId, "TRY", 0)),
                StubGateway.Json(HttpStatusCode.Created, StubGateway.AccountJson(SecondId, "EUR", 0)));
        using var context = CreateContext(gateway);
        var page = context.Render<Wallets>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']"));

        // First attempt fails on the server: the action is unresolved.
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));

        // The user retries the same action.
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.FindAll("[data-testid='wallet-row']").Count.ShouldBe(1));
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();

        // The action succeeded; the next one is a new action.
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.FindAll("[data-testid='wallet-row']").Count.ShouldBe(2));

        var keys = gateway.To(HttpMethod.Post, "/api/accounts").Select(request => request.IdempotencyKey).ToArray();
        keys[1].ShouldBe(keys[0]);
        keys[2].ShouldNotBe(keys[1]);
    }

    [Fact]
    public void Problem_details_are_shown_as_error_message()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"))
            .OnPost("/api/accounts", StubGateway.Problem(HttpStatusCode.BadRequest, """
                {"type":"urn:ledgerline:problem:validation-failed","title":"One or more validation errors occurred.","status":400,
                 "errors":{"type":["Account type is not available for this caller."]},"traceId":"00-abc"}
                """));
        using var context = CreateContext(gateway);
        var page = context.Render<Wallets>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']"));

        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));
        page.Find("[data-testid='problem-title']").TextContent.ShouldBe("One or more validation errors occurred.");
        page.Find("[data-testid='problem']").TextContent.ShouldContain("Account type is not available for this caller.");
        page.Markup.ShouldNotContain("urn:ledgerline");
        page.Markup.ShouldNotContain("traceId");
        page.Markup.ShouldNotContain("ApiProblemException");
    }

    [Fact]
    public void Forbidden_is_shown_as_a_problem_and_does_not_log_in_again()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Status(HttpStatusCode.Forbidden));
        using var context = CreateContext(gateway);

        var page = context.Render<Wallets>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Forbidden"));
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Unreachable_gateway_is_shown_as_a_problem()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Throw(new HttpRequestException("Connection refused")));
        using var context = CreateContext(gateway);

        var page = context.Render<Wallets>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("The server could not be reached"));
        page.Markup.ShouldNotContain("Connection refused");
    }

    [Fact]
    public void Expired_session_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, tokens: new FakeTokenProvider(_ => null));

        var page = context.Render<Wallets>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fwallets");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void Rejected_token_401_shows_a_problem_with_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Status(HttpStatusCode.Unauthorized));
        using var context = CreateContext(gateway);

        var page = context.Render<Wallets>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("The API did not accept your session"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fwallets");
        Redirects(context).ShouldBeEmpty();
        gateway.To(HttpMethod.Get, "/api/accounts").Count.ShouldBe(1);
    }

    [Fact]
    public void Circuit_without_a_session_id_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, sessionId: null);

        var page = context.Render<Wallets>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fwallets");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    [Fact]
    public void Session_ending_while_opening_a_wallet_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"))
            .OnPost("/api/accounts", StubGateway.Json(HttpStatusCode.Created, StubGateway.AccountJson(FirstId, "TRY", 0)));
        var requests = 0;
        // The token is there for the first call (the list) and gone for the second (the open): the session ended meanwhile.
        using var context = CreateContext(gateway, tokens: new FakeTokenProvider(_ => Interlocked.Increment(ref requests) == 1 ? "access" : null));
        var page = context.Render<Wallets>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']"));

        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fwallets");
        Redirects(context).ShouldBeEmpty();
        gateway.To(HttpMethod.Post, "/api/accounts").ShouldBeEmpty();
    }
}
