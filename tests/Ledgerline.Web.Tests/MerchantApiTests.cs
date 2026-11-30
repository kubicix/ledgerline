using System.Net;
using Ledgerline.Web.Api;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

/// <summary>The merchant payment calls of <see cref="LedgerlineApi"/>: routes, bodies, headers and the page envelope.</summary>
public class MerchantApiTests
{
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";
    private const string RefundId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e60";

    [Fact]
    public async Task CreatePayment_posts_the_body_with_the_capture_mode_and_the_key()
    {
        var gateway = new StubGateway().OnPost("/api/payments", Json(HttpStatusCode.Accepted, MerchantPaymentJson(PaymentId, "Processing")));
        var request = new CreatePaymentRequest(Guid.Parse(CustomerWalletId), Guid.Parse(MerchantWalletId), 2500, "TRY", "Manual");

        var payment = await LedgerlineApiTests.Client(gateway).CreatePaymentAsync(request, "key-1", TestContext.Current.CancellationToken);

        payment.Status.ShouldBe("Processing");
        var post = gateway.To(HttpMethod.Post, "/api/payments").ShouldHaveSingleItem();
        post.Body.ShouldBe($$"""{"customerAccountId":"{{CustomerWalletId}}","merchantAccountId":"{{MerchantWalletId}}","amountMinor":2500,"currency":"TRY","captureMode":"Manual"}""");
        post.IdempotencyKey.ShouldBe("key-1");
    }

    [Fact]
    public async Task Full_capture_sends_no_body_and_a_partial_capture_sends_the_amount()
    {
        var gateway = new StubGateway().OnPost($"/api/payments/{PaymentId}/capture", Json(HttpStatusCode.Accepted, MerchantPaymentJson(PaymentId, "Capturing")));
        var api = LedgerlineApiTests.Client(gateway);

        await api.CapturePaymentAsync(Guid.Parse(PaymentId), null, "key-full", TestContext.Current.CancellationToken);
        await api.CapturePaymentAsync(Guid.Parse(PaymentId), 700, "key-partial", TestContext.Current.CancellationToken);

        var posts = gateway.To(HttpMethod.Post, $"/api/payments/{PaymentId}/capture");
        posts[0].Body.ShouldBeNull();
        posts[0].IdempotencyKey.ShouldBe("key-full");
        posts[1].Body.ShouldBe("""{"amountMinor":700}""");
        posts[1].IdempotencyKey.ShouldBe("key-partial");
    }

    [Fact]
    public async Task Void_posts_to_the_void_route_with_no_body()
    {
        var gateway = new StubGateway().OnPost($"/api/payments/{PaymentId}/void", Json(HttpStatusCode.Accepted, MerchantPaymentJson(PaymentId, "Voiding")));

        var payment = await LedgerlineApiTests.Client(gateway).VoidPaymentAsync(Guid.Parse(PaymentId), "key-void", TestContext.Current.CancellationToken);

        payment.Status.ShouldBe("Voiding");
        var post = gateway.To(HttpMethod.Post, $"/api/payments/{PaymentId}/void").ShouldHaveSingleItem();
        post.Body.ShouldBeNull();
        post.IdempotencyKey.ShouldBe("key-void");
    }

    [Fact]
    public async Task Refund_posts_the_amount_and_returns_the_refund()
    {
        var gateway = new StubGateway().OnPost($"/api/payments/{PaymentId}/refunds", Json(HttpStatusCode.Accepted, RefundJson(RefundId, PaymentId, 250, "Processing")));

        var refund = await LedgerlineApiTests.Client(gateway).CreateRefundAsync(Guid.Parse(PaymentId), 250, "key-refund", TestContext.Current.CancellationToken);

        refund.Status.ShouldBe("Processing");
        refund.AmountMinor.ShouldBe(250);
        var post = gateway.To(HttpMethod.Post, $"/api/payments/{PaymentId}/refunds").ShouldHaveSingleItem();
        post.Body.ShouldBe("""{"amountMinor":250}""");
        post.IdempotencyKey.ShouldBe("key-refund");
    }

    [Fact]
    public async Task ListPayments_reads_the_page_envelope_and_escapes_the_cursor()
    {
        var gateway = new StubGateway()
            .OnGet($"/api/payments?accountId={MerchantWalletId}", Json(HttpStatusCode.OK, PageJson("a+b/c==", MerchantPaymentJson(PaymentId, "Authorized"))))
            .OnGet($"/api/payments?accountId={MerchantWalletId}&cursor=a%2Bb%2Fc%3D%3D", Json(HttpStatusCode.OK, PageJson(null)));
        var api = LedgerlineApiTests.Client(gateway);

        var first = await api.ListPaymentsAsync(Guid.Parse(MerchantWalletId), null, TestContext.Current.CancellationToken);
        var second = await api.ListPaymentsAsync(Guid.Parse(MerchantWalletId), first.NextCursor, TestContext.Current.CancellationToken);

        first.Items.ShouldHaveSingleItem().Status.ShouldBe("Authorized");
        first.NextCursor.ShouldBe("a+b/c==");
        second.Items.ShouldBeEmpty();
        second.NextCursor.ShouldBeNull();
        gateway.Requests.ShouldAllBe(request => request.IdempotencyKey == null);
    }

    [Fact]
    public async Task ListRefunds_reads_the_page_envelope()
    {
        var gateway = new StubGateway().OnGet($"/api/payments/{PaymentId}/refunds",
            Json(HttpStatusCode.OK, PageJson(null, RefundJson(RefundId, PaymentId, 250, "Failed", "Bank refused."))));

        var page = await LedgerlineApiTests.Client(gateway).ListRefundsAsync(Guid.Parse(PaymentId), null, TestContext.Current.CancellationToken);

        var refund = page.Items.ShouldHaveSingleItem();
        refund.Status.ShouldBe("Failed");
        refund.FailureReason.ShouldBe("Bank refused.");
        page.NextCursor.ShouldBeNull();
    }
}
