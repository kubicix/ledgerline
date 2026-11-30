using System.Net;
using System.Text.RegularExpressions;
using Bunit;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public partial class PayPageTests
{
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";
    private static readonly string PaymentPath = "/api/payments/" + PaymentId;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ValidKey();

    [Fact]
    public async Task Pay_creates_manual_capture_payment()
    {
        var time = new ManualTimeProvider();
        var gateway = Gateway(MerchantPaymentJson(PaymentId, "Processing", 2500), MerchantPaymentJson(PaymentId, "Authorized", 2500));
        using var context = CreateContext(gateway, "/pay", time: time);
        var page = context.Render<Pay>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='merchant']").Change(MerchantWalletId);
        page.Find("input[name='amount']").Change("25");
        page.Find("form").Submit();

        // The answer to the POST is shown at once, then the poller asks every 500 ms until the payment rests at Authorized.
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Processing"));
        await time.TickAsync(Step);
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Authorized"));
        var post = gateway.To(HttpMethod.Post, "/api/payments").ShouldHaveSingleItem();
        post.Body.ShouldBe($$"""{"customerAccountId":"{{CustomerWalletId}}","merchantAccountId":"{{MerchantWalletId}}","amountMinor":2500,"currency":"TRY","captureMode":"Manual"}""");
        post.IdempotencyKey.ShouldNotBeNull();
        ValidKey().IsMatch(post.IdempotencyKey).ShouldBeTrue(post.IdempotencyKey);
        post.Authorization.ShouldBe("Bearer access-of-sid-1");
        page.Find("[data-testid='payment-amount']").TextContent.ShouldBe("25.00 TRY");
        page.Find("a[data-testid='payment-detail-link']").GetAttribute("href").ShouldBe("payments/" + PaymentId);
        // Authorized is where a manual-capture payment rests: no more polling, and nothing to refresh.
        time.PendingTimers.ShouldBe(0);
        page.FindAll("button[data-testid='refresh']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(1);
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Pay_that_is_Authorized_in_the_answer_to_the_post_asks_nothing_more()
    {
        var gateway = Gateway(MerchantPaymentJson(PaymentId, "Authorized", 2500));
        using var context = CreateContext(gateway, "/pay", time: new ManualTimeProvider());
        var page = context.Render<Pay>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='merchant']").Change(MerchantWalletId);
        page.Find("input[name='amount']").Change("25");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Authorized"));
        gateway.To(HttpMethod.Get, PaymentPath).ShouldBeEmpty();
    }

    [Fact]
    public async Task Pay_stops_at_a_final_status_too()
    {
        var time = new ManualTimeProvider();
        var gateway = Gateway(MerchantPaymentJson(PaymentId, "Processing", 2500),
            MerchantPaymentJson(PaymentId, "Rejected", 2500, failureReason: "Risk rejected the payment."));
        using var context = CreateContext(gateway, "/pay", time: time);
        var page = context.Render<Pay>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        page.Find("input[name='merchant']").Change(MerchantWalletId);
        page.Find("input[name='amount']").Change("25");
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Processing"));

        await time.TickAsync(Step);

        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Rejected"));
        page.Find("[data-testid='failure-reason']").TextContent.ShouldContain("Risk rejected");
        time.PendingTimers.ShouldBe(0);
    }

    [Fact]
    public void Pay_fills_the_merchant_field_from_the_query_when_it_is_a_wallet_id()
    {
        using var context = CreateContext(Gateway(), "/pay?merchant=" + MerchantWalletId, time: new ManualTimeProvider());

        var page = context.Render<Pay>();

        page.WaitForAssertion(() => page.Find("input[name='merchant']").GetAttribute("value").ShouldBe(MerchantWalletId));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    public void Pay_ignores_a_merchant_query_value_that_is_not_a_wallet_id(string value)
    {
        using var context = CreateContext(Gateway(), "/pay?merchant=" + value, time: new ManualTimeProvider());

        var page = context.Render<Pay>();

        page.WaitForAssertion(() => page.Find("select[name='wallet']"));
        (page.Find("input[name='merchant']").GetAttribute("value") ?? "").ShouldBe("");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    public void Pay_without_a_readable_merchant_id_sends_nothing(string merchant)
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/pay", time: new ManualTimeProvider());
        var page = context.Render<Pay>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        if (merchant.Length > 0) page.Find("input[name='merchant']").Change(merchant);
        page.Find("input[name='amount']").Change("5");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='merchant-error']").TextContent.ShouldContain("merchant wallet id"));
        gateway.To(HttpMethod.Post, "/api/payments").ShouldBeEmpty();
    }

    [Fact]
    public void Pay_with_an_amount_that_cannot_be_read_sends_nothing()
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/pay", time: new ManualTimeProvider());
        var page = context.Render<Pay>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='merchant']").Change(MerchantWalletId);
        page.Find("input[name='amount']").Change("1.005");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='amount-error']"));
        gateway.To(HttpMethod.Post, "/api/payments").ShouldBeEmpty();
    }

    [Fact]
    public void Pay_shows_the_problem_the_api_gives_for_a_merchant_wallet_that_does_not_exist()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(CustomerWalletId, "TRY", 10000) + "]"))
            .OnPost("/api/payments", Problem(HttpStatusCode.NotFound,
                """{"type":"urn:ledgerline:problem:not-found","title":"Not found","status":404,"detail":"The account or payment was not found."}"""));
        using var context = CreateContext(gateway, "/pay", time: new ManualTimeProvider());
        var page = context.Render<Pay>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='merchant']").Change(MerchantWalletId);
        page.Find("input[name='amount']").Change("5");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Not found"));
        page.FindAll("[data-testid='payment-status']").ShouldBeEmpty();
    }

    [Fact]
    public void Pay_without_a_wallet_says_so_and_offers_no_form()
    {
        using var context = CreateContext(new StubGateway().OnGet("/api/accounts", Json(HttpStatusCode.OK, "[]")), "/pay", time: new ManualTimeProvider());

        var page = context.Render<Pay>();

        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']").TextContent.ShouldContain("no wallets"));
        page.FindAll("form").ShouldBeEmpty();
    }

    [Fact]
    public void Pay_page_with_an_ended_session_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/pay", tokens: new FakeTokenProvider(_ => null), time: new ManualTimeProvider());

        var page = context.Render<Pay>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fpay");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    /// <summary>A gateway with one TRY customer wallet, a POST that answers 202 with the first payment, and the rest as the answers for the payment.</summary>
    private static StubGateway Gateway(params string[] payments)
    {
        var gateway = new StubGateway().OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(CustomerWalletId, "TRY", 10000) + "]"));
        if (payments.Length == 0) return gateway;
        gateway.OnPost("/api/payments", Json(HttpStatusCode.Accepted, payments[0]));
        return payments.Length == 1 ? gateway : gateway.OnGet(PaymentPath, [.. payments.Skip(1).Select(payment => Json(HttpStatusCode.OK, payment))]);
    }
}
