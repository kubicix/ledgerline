using System.Net;
using System.Text.RegularExpressions;
using Bunit;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;

namespace Ledgerline.Web.Tests;

public partial class TopUpPageTests
{
    private const string WalletId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90";
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";
    private static readonly string PaymentPath = "/api/payments/" + PaymentId;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ValidKey();

    [Fact]
    public async Task TopUp_submits_and_shows_Completed_after_polling()
    {
        var time = new ManualTimeProvider();
        var gateway = Gateway(StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Processing")),
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Completed")));
        using var context = CreateContext(gateway, "/topup", time: time);
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='amount']").Change("12.50");
        page.Find("form").Submit();

        // The answer to the POST is shown at once; the poller then asks every 500 ms.
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Processing"));
        await time.TickAsync(Step);
        await time.TickAsync(Step);
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Completed"));
        page.Find("[data-testid='payment-amount']").TextContent.ShouldBe("12.50 TRY");
        page.FindAll("[data-testid='failure-reason']").ShouldBeEmpty();
        page.FindAll("[data-testid='in-progress']").ShouldBeEmpty();
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        var post = gateway.To(HttpMethod.Post, "/api/topups").ShouldHaveSingleItem();
        post.Body.ShouldBe($$"""{"accountId":"{{WalletId}}","amountMinor":1250,"currency":"TRY","cardToken":"tok_ok"}""");
        post.IdempotencyKey.ShouldNotBeNull();
        ValidKey().IsMatch(post.IdempotencyKey).ShouldBeTrue(post.IdempotencyKey);
        post.Authorization.ShouldBe("Bearer access-of-sid-1");
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(2);
        gateway.To(HttpMethod.Get, PaymentPath).ShouldAllBe(request => request.Authorization == "Bearer access-of-sid-1");
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void TopUp_sends_the_card_token_the_user_picked()
    {
        var gateway = Gateway(StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Failed", failureReason: "Card declined.")));
        using var context = CreateContext(gateway, "/topup", time: new ManualTimeProvider());
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='amount']").Change("1");
        page.Find("select[name='card']").Change("tok_declined");
        page.Find("form").Submit();

        page.WaitForAssertion(() => gateway.To(HttpMethod.Post, "/api/topups").Count.ShouldBe(1));
        gateway.To(HttpMethod.Post, "/api/topups")[0].Body.ShouldBe($$"""{"accountId":"{{WalletId}}","amountMinor":100,"currency":"TRY","cardToken":"tok_declined"}""");
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.005")]
    [InlineData("-1")]
    public void TopUp_with_an_amount_that_cannot_be_read_sends_nothing(string text)
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/topup", time: new ManualTimeProvider());
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        if (text.Length > 0) page.Find("input[name='amount']").Change(text);
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='amount-error']").TextContent.ShouldContain("amount"));
        gateway.To(HttpMethod.Post, "/api/topups").ShouldBeEmpty();
    }

    [Fact]
    public void TopUp_shows_the_problem_the_api_gives_and_nothing_else()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(WalletId, "TRY", 0) + "]"))
            .OnPost("/api/topups", StubGateway.Problem(HttpStatusCode.BadRequest, """
                {"type":"urn:ledgerline:problem:validation-failed","title":"One or more validation errors occurred.","status":400,
                 "errors":{"amountMinor":["Amount is outside the supported range."]},"traceId":"00-abc"}
                """));
        using var context = CreateContext(gateway, "/topup", time: new ManualTimeProvider());
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='amount']").Change("0");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("One or more validation errors occurred."));
        page.Find("[data-testid='problem']").TextContent.ShouldContain("Amount is outside the supported range.");
        page.FindAll("[data-testid='payment-status']").ShouldBeEmpty();
        page.Markup.ShouldNotContain("traceId");
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public async Task TopUp_retry_after_a_server_error_reuses_the_key_and_a_new_top_up_gets_a_new_one()
    {
        var time = new ManualTimeProvider();
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(WalletId, "TRY", 0) + "]"))
            .OnPost("/api/topups",
                StubGateway.Status(HttpStatusCode.ServiceUnavailable),
                StubGateway.Json(HttpStatusCode.Accepted, StubGateway.PaymentJson(PaymentId, "Processing")),
                StubGateway.Json(HttpStatusCode.Accepted, StubGateway.PaymentJson(PaymentId, "Processing")))
            .OnGet(PaymentPath, StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Completed")));
        using var context = CreateContext(gateway, "/topup", time: time);
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='amount']").Change("5");

        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));
        page.Find("form").Submit();
        await time.TickAsync(Step);
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Completed"));
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        page.Find("form").Submit();
        await time.TickAsync(Step);
        page.WaitForAssertion(() => gateway.To(HttpMethod.Post, "/api/topups").Count.ShouldBe(3));

        var keys = gateway.To(HttpMethod.Post, "/api/topups").Select(request => request.IdempotencyKey).ToArray();
        keys[1].ShouldBe(keys[0]);
        keys[2].ShouldNotBe(keys[1]);
    }

    [Fact]
    public void TopUp_with_a_reused_key_shows_the_422_problem_and_the_next_submit_sends_a_new_key()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(WalletId, "TRY", 0) + "]"))
            .OnPost("/api/topups",
                StubGateway.Problem(HttpStatusCode.UnprocessableEntity, """
                    {"type":"urn:ledgerline:problem:idempotency-key-reused","title":"Idempotency key reused","status":422,
                     "detail":"The idempotency key was used for a different request."}
                    """),
                StubGateway.Json(HttpStatusCode.Accepted, StubGateway.PaymentJson(PaymentId, "Failed", failureReason: "Card declined.")));
        using var context = CreateContext(gateway, "/topup", time: new ManualTimeProvider());
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='amount']").Change("5");

        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Idempotency key reused"));
        page.Find("[data-testid='problem-detail']").TextContent.ShouldContain("different request");
        page.FindAll("[data-testid='wallet-not-known-hint']").ShouldBeEmpty();
        page.FindAll("[data-testid='payment-status']").ShouldBeEmpty();
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Failed"));

        var keys = gateway.To(HttpMethod.Post, "/api/topups").Select(request => request.IdempotencyKey).ToArray();
        keys.Length.ShouldBe(2);
        keys[1].ShouldNotBe(keys[0]);
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
    }

    [Fact]
    public void TopUp_answered_2xx_with_an_unreadable_body_is_shown_as_a_problem_and_the_next_submit_sends_the_same_key()
    {
        // The server accepted the request but the answer cannot be read: a new key could create a second payment.
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(WalletId, "TRY", 0) + "]"))
            .OnPost("/api/topups",
                StubGateway.Json(HttpStatusCode.Accepted, "{not json"),
                StubGateway.Json(HttpStatusCode.Accepted, StubGateway.PaymentJson(PaymentId, "Failed", failureReason: "Card declined.")));
        using var context = CreateContext(gateway, "/topup", time: new ManualTimeProvider());
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='amount']").Change("5");

        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Request failed"));
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Failed"));

        var keys = gateway.To(HttpMethod.Post, "/api/topups").Select(request => request.IdempotencyKey).ToArray();
        keys.Length.ShouldBe(2);
        keys[1].ShouldBe(keys[0]);
    }

    [Fact]
    public void TopUp_that_answers_404_adds_a_hint_that_a_new_wallet_can_take_a_moment()
    {
        // payments spec section 3: account_refs is eventually consistent, so a wallet opened a moment ago can give 404.
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(WalletId, "TRY", 0) + "]"))
            .OnPost("/api/topups", StubGateway.Problem(HttpStatusCode.NotFound,
                """{"type":"urn:ledgerline:problem:not-found","title":"Not found","status":404,"detail":"The account or payment was not found."}"""));
        using var context = CreateContext(gateway, "/topup", time: new ManualTimeProvider());
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='amount']").Change("5");

        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Not found"));
        page.Find("[data-testid='wallet-not-known-hint']").TextContent.ShouldContain("opened a moment ago");
        page.Find("[data-testid='wallet-not-known-hint']").TextContent.ShouldContain("try again");
    }

    [Fact]
    public async Task TopUp_that_is_still_processing_after_30_seconds_says_so_and_a_refresh_asks_again()
    {
        var time = new ManualTimeProvider();
        var processing = StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Processing"));
        var gateway = Gateway([.. Enumerable.Repeat(processing, 60), StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Completed"))]);
        using var context = CreateContext(gateway, "/topup", time: time);
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='amount']").Change("12.50");
        page.Find("form").Submit();

        for (var tick = 0; tick < 60; tick++) await time.TickAsync(Step);

        page.WaitForAssertion(() => page.Find("[data-testid='in-progress']").TextContent.ShouldContain("still in progress"));
        page.Find("[data-testid='status']").TextContent.ShouldBe("Processing");
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        page.Find("button[data-testid='refresh']").Click();
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Completed"));
        page.FindAll("[data-testid='in-progress']").ShouldBeEmpty();
        page.FindAll("button[data-testid='refresh']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(61);
    }

    [Fact]
    public async Task Leaving_the_page_stops_the_polling()
    {
        var time = new ManualTimeProvider();
        var gateway = Gateway(StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Processing")));
        var context = CreateContext(gateway, "/topup", time: time);
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='amount']").Change("12.50");
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Processing"));
        await time.WaitUntilArmedAsync();

        // Disposing the context disposes the page, as leaving it would.
        await context.DisposeAsync();

        await ManualTimeProvider.WaitUntilAsync(() => time.PendingTimers == 0, "The poller's timer was not disarmed.");
        gateway.To(HttpMethod.Get, PaymentPath).ShouldBeEmpty();
    }

    [Fact]
    public void TopUp_without_a_wallet_says_so_and_offers_no_form()
    {
        using var context = CreateContext(new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]")), "/topup", time: new ManualTimeProvider());

        var page = context.Render<TopUp>();

        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']").TextContent.ShouldContain("no wallets"));
        page.FindAll("form").ShouldBeEmpty();
    }

    [Fact]
    public void TopUp_page_with_an_ended_session_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/topup", tokens: new FakeTokenProvider(_ => null), time: new ManualTimeProvider());

        var page = context.Render<TopUp>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Ftopup");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Session_ending_during_a_poll_shows_a_login_link_and_does_not_navigate()
    {
        var time = new ManualTimeProvider();
        var gateway = Gateway(StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Processing")));
        var calls = 0;
        // Tokens for the wallet list, the POST and the first poll; the session ends before the second poll (a logout elsewhere).
        using var context = CreateContext(gateway, "/topup", tokens: new FakeTokenProvider(_ => Interlocked.Increment(ref calls) <= 3 ? "access" : null), time: time);
        var page = context.Render<TopUp>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='amount']").Change("12.50");
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Processing"));

        await time.TickAsync(Step);
        await time.TickAsync(Step);

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Ftopup");
        Redirects(context).ShouldBeEmpty();
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(1);
        time.PendingTimers.ShouldBe(0);
    }

    /// <summary>A gateway with one TRY wallet, a POST that answers 202 Processing, and the given answers for the payment.</summary>
    private static StubGateway Gateway(params Func<HttpResponseMessage>[] paymentAnswers)
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(WalletId, "TRY", 0) + "]"))
            .OnPost("/api/topups", StubGateway.Json(HttpStatusCode.Accepted, StubGateway.PaymentJson(PaymentId, "Processing")));
        return paymentAnswers.Length == 0 ? gateway : gateway.OnGet(PaymentPath, paymentAnswers);
    }
}
