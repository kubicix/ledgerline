using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public class MerchantPaymentsPageTests
{
    private const string OtherMerchantWalletId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e81";
    private static readonly string ListPath = $"/api/payments?accountId={MerchantWalletId}";
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    private static readonly string[] AllStatuses =
        ["Processing", "Authorized", "Capturing", "Captured", "Voiding", "Voided", "Completed", "Compensating", "Compensated", "Rejected", "Failed", "ManualReview"];

    private static string Id(int n) => $"0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e{n:x2}";

    private static string PaymentPath(string id) => "/api/payments/" + id;

    [Fact]
    public void Merchant_sees_capture_and_void_only_for_Authorized()
    {
        // One payment per status; the amounts say "captured and not refunded" everywhere so only the status can decide.
        var payments = AllStatuses.Select((status, index) => MerchantPaymentJson(Id(index + 1), status, 10000, capturedMinor: 10000)).ToArray();
        using var context = CreateContext(Gateway(payments), "/merchant/payments", time: new ManualTimeProvider());

        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.FindAll("tr[data-testid='payment-row']").Count.ShouldBe(AllStatuses.Length));

        var authorized = Id(Array.IndexOf(AllStatuses, "Authorized") + 1);
        RowsWith(page, "capture-full").ShouldBe([authorized]);
        RowsWith(page, "capture-partial").ShouldBe([authorized]);
        RowsWith(page, "void").ShouldBe([authorized]);
        // The Authorized row offers all three; nothing else does.
        page.FindAll($"tr[data-payment-id='{authorized}'] button").Count(button => button.GetAttribute("data-testid") is "capture-full" or "capture-partial" or "void").ShouldBe(3);
    }

    [Fact]
    public void Refund_is_offered_only_for_Captured_with_remaining_amount()
    {
        var statusRows = AllStatuses.Select((status, index) => MerchantPaymentJson(Id(index + 1), status, 10000, capturedMinor: 10000)).ToList();
        statusRows.Add(MerchantPaymentJson(Id(0x20), "Captured", 10000, capturedMinor: 10000, refundedMinor: 10000));
        statusRows.Add(MerchantPaymentJson(Id(0x21), "Captured", 10000, capturedMinor: 10000, refundedMinor: 2500));
        statusRows.Add(MerchantPaymentJson(Id(0x22), "Captured", 10000, capturedMinor: 4000, refundedMinor: 4000));
        statusRows.Add(MerchantPaymentJson(Id(0x23), "Captured", 10000, capturedMinor: 0, refundedMinor: 0));
        using var context = CreateContext(Gateway([.. statusRows]), "/merchant/payments", time: new ManualTimeProvider());

        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.FindAll("tr[data-testid='payment-row']").Count.ShouldBe(statusRows.Count));

        var captured = Id(Array.IndexOf(AllStatuses, "Captured") + 1);
        // The Captured row with nothing refunded yet and the one that is partly refunded; not the fully refunded ones, not any other status.
        RowsWith(page, "refund").ShouldBe([captured, Id(0x21)], ignoreOrder: true);
        RowsWith(page, "capture-full").ShouldBe([Id(2)]);
    }

    [Fact]
    public async Task Full_capture_sends_no_body_then_follows_the_payment_to_Captured()
    {
        var time = new ManualTimeProvider();
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000, authorizationExpiresAt: "2026-11-20T10:15:31Z"))
            .OnPost(PaymentPath(id) + "/capture", Json(HttpStatusCode.Accepted, MerchantPaymentJson(id, "Capturing", 10000)))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000)));
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='capture-full']"));

        page.Find("button[data-testid='capture-full']").Click();

        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Capturing"));
        await time.TickAsync(Step);
        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Captured"));
        var post = gateway.To(HttpMethod.Post, PaymentPath(id) + "/capture").ShouldHaveSingleItem();
        post.Body.ShouldBeNull();
        post.IdempotencyKey.ShouldNotBeNull();
        post.Authorization.ShouldBe("Bearer access-of-sid-1");
        page.FindAll("button[data-testid='capture-full']").ShouldBeEmpty();
        page.FindAll("button[data-testid='void']").ShouldBeEmpty();
        page.Find("button[data-testid='refund']");
        page.Find("[data-testid='row-captured']").TextContent.ShouldBe("100.00 TRY");
        time.PendingTimers.ShouldBe(0);
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public async Task Partial_capture_sends_the_amount_in_minor_units()
    {
        var time = new ManualTimeProvider();
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000))
            .OnPost(PaymentPath(id) + "/capture", Json(HttpStatusCode.Accepted, MerchantPaymentJson(id, "Capturing", 10000)))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 3050)));
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='capture-partial']"));

        page.Find("input[name='capture-amount']").Change("30.50");
        page.Find("button[data-testid='capture-partial']").Click();
        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Capturing"));
        await time.TickAsync(Step);

        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Captured"));
        gateway.To(HttpMethod.Post, PaymentPath(id) + "/capture").ShouldHaveSingleItem().Body.ShouldBe("""{"amountMinor":3050}""");
        page.Find("[data-testid='row-captured']").TextContent.ShouldBe("30.50 TRY");
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.005")]
    public void Partial_capture_without_a_readable_amount_sends_nothing_and_never_falls_back_to_a_full_capture(string text)
    {
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='capture-partial']"));

        if (text.Length > 0) page.Find("input[name='capture-amount']").Change(text);
        page.Find("button[data-testid='capture-partial']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='row-amount-error']").TextContent.ShouldContain("amount"));
        gateway.To(HttpMethod.Post, PaymentPath(id) + "/capture").ShouldBeEmpty();
    }

    [Fact]
    public async Task Void_follows_the_payment_to_Voided()
    {
        var time = new ManualTimeProvider();
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000))
            .OnPost(PaymentPath(id) + "/void", Json(HttpStatusCode.Accepted, MerchantPaymentJson(id, "Voiding", 10000)))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Voided", 10000)));
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='void']"));

        page.Find("button[data-testid='void']").Click();
        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Voiding"));
        await time.TickAsync(Step);

        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Voided"));
        var post = gateway.To(HttpMethod.Post, PaymentPath(id) + "/void").ShouldHaveSingleItem();
        post.Body.ShouldBeNull();
        post.IdempotencyKey.ShouldNotBeNull();
        page.FindAll("button[data-testid='void']").ShouldBeEmpty();
        time.PendingTimers.ShouldBe(0);
    }

    [Fact]
    public async Task A_rejected_capture_that_goes_back_to_Authorized_stops_the_polling_and_shows_the_reason()
    {
        var time = new ManualTimeProvider();
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000))
            .OnPost(PaymentPath(id) + "/capture", Json(HttpStatusCode.Accepted, MerchantPaymentJson(id, "Capturing", 10000)))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Authorized", 10000, failureReason: "Ledger rejected the capture.")));
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='capture-full']"));

        page.Find("button[data-testid='capture-full']").Click();
        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Capturing"));
        await time.TickAsync(Step);

        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Authorized"));
        page.Find("[data-testid='row-failure-reason']").TextContent.ShouldContain("Ledger rejected the capture.");
        page.Find("button[data-testid='capture-full']");
        time.PendingTimers.ShouldBe(0);
        gateway.To(HttpMethod.Get, PaymentPath(id)).Count.ShouldBe(1);
    }

    [Fact]
    public void A_retry_of_the_same_action_keeps_its_key_and_each_payment_and_action_kind_has_its_own()
    {
        var time = new ManualTimeProvider();
        var first = Id(1);
        var second = Id(2);
        var third = Id(3);
        var gateway = Gateway(MerchantPaymentJson(first, "Authorized", 10000), MerchantPaymentJson(second, "Authorized", 10000), MerchantPaymentJson(third, "Authorized", 10000))
            .OnPost(PaymentPath(first) + "/capture",
                Status(HttpStatusCode.ServiceUnavailable),
                Json(HttpStatusCode.Accepted, MerchantPaymentJson(first, "Captured", 10000, capturedMinor: 10000)))
            .OnPost(PaymentPath(second) + "/capture", Json(HttpStatusCode.Accepted, MerchantPaymentJson(second, "Captured", 10000, capturedMinor: 10000)))
            .OnPost(PaymentPath(third) + "/capture", Status(HttpStatusCode.ServiceUnavailable))
            .OnPost(PaymentPath(third) + "/void", Json(HttpStatusCode.Accepted, MerchantPaymentJson(third, "Voided", 10000)));
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.FindAll("button[data-testid='capture-full']").Count.ShouldBe(3));

        page.Find($"tr[data-payment-id='{first}'] button[data-testid='capture-full']").Click();
        page.WaitForAssertion(() => page.Find($"tr[data-payment-id='{first}'] [data-testid='problem']"));
        page.Find($"tr[data-payment-id='{first}'] button[data-testid='capture-full']").Click();
        page.WaitForAssertion(() => RowStatus(page, first).ShouldBe("Captured"));
        page.Find($"tr[data-payment-id='{second}'] button[data-testid='capture-full']").Click();
        page.WaitForAssertion(() => RowStatus(page, second).ShouldBe("Captured"));
        // On the third payment a capture fails with a retryable error, then the merchant voids it instead.
        page.Find($"tr[data-payment-id='{third}'] button[data-testid='capture-full']").Click();
        page.WaitForAssertion(() => page.Find($"tr[data-payment-id='{third}'] [data-testid='problem']"));
        page.Find($"tr[data-payment-id='{third}'] button[data-testid='void']").Click();
        page.WaitForAssertion(() => RowStatus(page, third).ShouldBe("Voided"));

        var firstKeys = gateway.To(HttpMethod.Post, PaymentPath(first) + "/capture").Select(request => request.IdempotencyKey).ToArray();
        firstKeys.Length.ShouldBe(2);
        firstKeys[1].ShouldBe(firstKeys[0]);
        var secondKey = gateway.To(HttpMethod.Post, PaymentPath(second) + "/capture").ShouldHaveSingleItem().IdempotencyKey;
        var thirdCaptureKey = gateway.To(HttpMethod.Post, PaymentPath(third) + "/capture").ShouldHaveSingleItem().IdempotencyKey;
        var thirdVoidKey = gateway.To(HttpMethod.Post, PaymentPath(third) + "/void").ShouldHaveSingleItem().IdempotencyKey;
        new[] { firstKeys[0], secondKey, thirdCaptureKey, thirdVoidKey }.Distinct().Count().ShouldBe(4);
    }

    [Fact]
    public async Task Refund_posts_the_amount_and_follows_the_refund_and_the_payment()
    {
        var time = new ManualTimeProvider();
        var id = Id(1);
        var refundId = Id(0x60);
        var gateway = Gateway(MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000))
            .OnPost(PaymentPath(id) + "/refunds", Json(HttpStatusCode.Accepted, RefundJson(refundId, id, 2500, "Processing")))
            .OnGet(PaymentPath(id) + "/refunds", Json(HttpStatusCode.OK, PageJson(null, RefundJson(refundId, id, 2500, "Completed"))))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000, refundedMinor: 2500)));
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='refund']"));

        page.Find("input[name='refund-amount']").Change("25");
        page.Find("button[data-testid='refund']").Click();
        page.WaitForAssertion(() => page.Find("[data-testid='refund-result']").TextContent.ShouldContain("Processing"));
        await time.TickAsync(Step);

        page.WaitForAssertion(() => page.Find("[data-testid='refund-result']").TextContent.ShouldContain("Completed"));
        page.WaitForAssertion(() => page.Find("[data-testid='row-refunded']").TextContent.ShouldBe("25.00 TRY"));
        var post = gateway.To(HttpMethod.Post, PaymentPath(id) + "/refunds").ShouldHaveSingleItem();
        post.Body.ShouldBe("""{"amountMinor":2500}""");
        post.IdempotencyKey.ShouldNotBeNull();
        // There is 75.00 left to refund, so the action stays on offer.
        page.Find("button[data-testid='refund']");
        time.PendingTimers.ShouldBe(0);
    }

    [Fact]
    public async Task A_failed_refund_shows_its_reason()
    {
        var time = new ManualTimeProvider();
        var id = Id(1);
        var refundId = Id(0x60);
        var gateway = Gateway(MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000))
            .OnPost(PaymentPath(id) + "/refunds", Json(HttpStatusCode.Accepted, RefundJson(refundId, id, 2500, "Processing")))
            .OnGet(PaymentPath(id) + "/refunds", Json(HttpStatusCode.OK, PageJson(null, RefundJson(refundId, id, 2500, "Failed", "The bank refused the refund."))))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000)));
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='refund']"));

        page.Find("input[name='refund-amount']").Change("25");
        page.Find("button[data-testid='refund']").Click();
        page.WaitForAssertion(() => page.Find("[data-testid='refund-result']"));
        await time.TickAsync(Step);

        page.WaitForAssertion(() => page.Find("[data-testid='refund-result']").TextContent.ShouldContain("The bank refused the refund."));
        page.Find("[data-testid='row-refunded']").TextContent.ShouldBe("0.00 TRY");
    }

    [Fact]
    public void A_capture_refused_because_the_payment_moved_on_elsewhere_shows_the_problem_and_the_real_state()
    {
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000))
            .OnPost(PaymentPath(id) + "/capture", Problem(HttpStatusCode.Conflict,
                """{"type":"urn:ledgerline:problem:invalid-state","title":"Invalid state","status":409,"detail":"The payment is not authorized."}"""))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Voided", 10000)));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='capture-full']"));

        page.Find("button[data-testid='capture-full']").Click();

        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Voided"));
        page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Invalid state");
        page.Find("[data-testid='problem-detail']").TextContent.ShouldBe("The payment is not authorized.");
        page.FindAll("button[data-testid='capture-full']").ShouldBeEmpty();
        page.FindAll("button[data-testid='void']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, PaymentPath(id)).ShouldHaveSingleItem();
    }

    [Fact]
    public void A_refund_refused_because_the_payment_changed_reads_the_payment_again_once()
    {
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000))
            .OnPost(PaymentPath(id) + "/refunds", Problem(HttpStatusCode.Conflict,
                """{"type":"urn:ledgerline:problem:invalid-state","title":"Invalid state","status":409,"detail":"Refund exceeds the remaining captured amount, including pending refunds."}"""))
            .OnGet(PaymentPath(id), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000, refundedMinor: 10000)));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='refund']"));

        page.Find("input[name='refund-amount']").Change("50");
        page.Find("button[data-testid='refund']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='row-refunded']").TextContent.ShouldBe("100.00 TRY"));
        page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Invalid state");
        page.FindAll("button[data-testid='refund']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, PaymentPath(id)).ShouldHaveSingleItem();
    }

    [Fact]
    public void A_retryable_failure_of_an_action_does_not_read_the_payment_again()
    {
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000))
            .OnPost(PaymentPath(id) + "/void", Status(HttpStatusCode.ServiceUnavailable));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='void']"));

        page.Find("button[data-testid='void']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));
        RowStatus(page, id).ShouldBe("Authorized");
        gateway.To(HttpMethod.Get, PaymentPath(id)).ShouldBeEmpty();
    }

    [Fact]
    public void Refund_shows_the_problem_the_api_gives_when_it_refuses()
    {
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000))
            .OnPost(PaymentPath(id) + "/refunds", Problem(HttpStatusCode.Conflict,
                """{"type":"urn:ledgerline:problem:invalid-state","title":"Invalid state","status":409,"detail":"Refund exceeds the remaining captured amount, including pending refunds."}"""));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='refund']"));

        page.Find("input[name='refund-amount']").Change("90");
        page.Find("button[data-testid='refund']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Invalid state"));
        page.Find("[data-testid='problem-detail']").TextContent.ShouldContain("pending refunds");
        page.FindAll("[data-testid='refund-result']").ShouldBeEmpty();
    }

    [Fact]
    public void Refund_without_a_readable_amount_sends_nothing()
    {
        var id = Id(1);
        var gateway = Gateway(MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='refund']"));

        page.Find("button[data-testid='refund']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='row-amount-error']"));
        gateway.To(HttpMethod.Post, PaymentPath(id) + "/refunds").ShouldBeEmpty();
    }

    [Fact]
    public async Task A_capture_still_in_progress_after_30_seconds_says_so_and_a_refresh_asks_again()
    {
        var time = new ManualTimeProvider();
        var id = Id(1);
        var capturing = Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Capturing", 10000));
        var gateway = Gateway(MerchantPaymentJson(id, "Authorized", 10000))
            .OnPost(PaymentPath(id) + "/capture", Json(HttpStatusCode.Accepted, MerchantPaymentJson(id, "Capturing", 10000)))
            .OnGet(PaymentPath(id), [.. Enumerable.Repeat(capturing, 60), Json(HttpStatusCode.OK, MerchantPaymentJson(id, "Captured", 10000, capturedMinor: 10000))]);
        using var context = CreateContext(gateway, "/merchant/payments", time: time);
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='capture-full']"));
        page.Find("button[data-testid='capture-full']").Click();

        for (var tick = 0; tick < 60; tick++) await time.TickAsync(Step);

        page.WaitForAssertion(() => page.Find("[data-testid='row-in-progress']").TextContent.ShouldContain("still in progress"));
        page.Find("button[data-testid='row-refresh']").Click();
        page.WaitForAssertion(() => RowStatus(page, id).ShouldBe("Captured"));
        page.FindAll("[data-testid='row-in-progress']").ShouldBeEmpty();
        page.FindAll("button[data-testid='row-refresh']").ShouldBeEmpty();
    }

    [Fact]
    public void Each_merchant_wallet_gets_a_payment_link_and_customer_wallets_are_not_listed()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + string.Join(",",
                AccountJson(CustomerWalletId, "TRY", 0),
                AccountJson(MerchantWalletId, "TRY", 0, type: "MerchantWallet"),
                AccountJson(OtherMerchantWalletId, "EUR", 0, type: "MerchantWallet")) + "]"))
            .OnGet(ListPath, Json(HttpStatusCode.OK, PageJson(null)));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());

        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.FindAll("select[name='wallet'] option").Select(option => option.GetAttribute("value")).ShouldBe([MerchantWalletId, OtherMerchantWalletId]);
        page.FindAll("a[data-testid='payment-link']").Select(link => link.GetAttribute("href"))
            .ShouldBe(["pay?merchant=" + MerchantWalletId, "pay?merchant=" + OtherMerchantWalletId]);
        page.Find("[data-testid='no-payments']");
    }

    [Fact]
    public void Picking_another_merchant_wallet_lists_its_payments()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(MerchantWalletId, "TRY", 0, type: "MerchantWallet") + "," +
                AccountJson(OtherMerchantWalletId, "TRY", 0, type: "MerchantWallet") + "]"))
            .OnGet(ListPath, Json(HttpStatusCode.OK, PageJson(null, MerchantPaymentJson(Id(1), "Authorized"))))
            .OnGet($"/api/payments?accountId={OtherMerchantWalletId}", Json(HttpStatusCode.OK, PageJson(null, MerchantPaymentJson(Id(2), "Voided"))));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("tr[data-payment-id='" + Id(1) + "']"));

        page.Find("select[name='wallet']").Change(OtherMerchantWalletId);

        page.WaitForAssertion(() => page.FindAll("tr[data-testid='payment-row']").Select(row => row.GetAttribute("data-payment-id")).ShouldBe([Id(2)]));
    }

    [Fact]
    public void Payments_are_listed_in_the_order_the_api_returns_them_and_load_more_follows_the_cursor()
    {
        // The older payment comes first on purpose: the page does not sort.
        var gateway = new StubGateway()
            .OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(MerchantWalletId, "TRY", 0, type: "MerchantWallet") + "]"))
            .OnGet(ListPath, Json(HttpStatusCode.OK, PageJson("next+1=",
                MerchantPaymentJson(Id(1), "Voided", createdAt: "2026-11-10T10:00:00Z"), MerchantPaymentJson(Id(2), "Voided", createdAt: "2026-11-13T10:00:00Z"))))
            .OnGet(ListPath + "&cursor=next%2B1%3D", Json(HttpStatusCode.OK, PageJson(null, MerchantPaymentJson(Id(3), "Voided", createdAt: "2026-11-01T10:00:00Z"))));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.FindAll("tr[data-testid='payment-row']").Count.ShouldBe(2));
        RowIds(page).ShouldBe([Id(1), Id(2)]);

        page.Find("button[data-testid='load-more']").Click();

        page.WaitForAssertion(() => RowIds(page).ShouldBe([Id(1), Id(2), Id(3)]));
        page.FindAll("button[data-testid='load-more']").ShouldBeEmpty();
    }

    [Fact]
    public void A_row_links_to_the_payment_detail_page()
    {
        using var context = CreateContext(Gateway(MerchantPaymentJson(Id(1), "Voided")), "/merchant/payments", time: new ManualTimeProvider());

        var page = context.Render<MerchantPayments>();

        page.WaitForAssertion(() => page.Find("a[data-testid='payment-detail-link']").GetAttribute("href").ShouldBe("payments/" + Id(1)));
    }

    [Fact]
    public void A_caller_without_merchant_wallets_is_told_so()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(CustomerWalletId, "TRY", 0) + "]"));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());

        var page = context.Render<MerchantPayments>();

        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']").TextContent.ShouldContain("no merchant wallets"));
        gateway.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public void A_403_for_a_caller_that_is_not_a_merchant_is_shown_as_a_problem()
    {
        var gateway = Gateway(MerchantPaymentJson(Id(1), "Authorized", 10000))
            .OnPost(PaymentPath(Id(1)) + "/void", Status(HttpStatusCode.Forbidden));
        using var context = CreateContext(gateway, "/merchant/payments", time: new ManualTimeProvider());
        var page = context.Render<MerchantPayments>();
        page.WaitForAssertion(() => page.Find("button[data-testid='void']"));

        page.Find("button[data-testid='void']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Forbidden"));
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Merchant_payments_page_with_an_ended_session_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/merchant/payments", tokens: new FakeTokenProvider(_ => null), time: new ManualTimeProvider());

        var page = context.Render<MerchantPayments>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fmerchant%2Fpayments");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    /// <summary>A gateway with one TRY merchant wallet and the given payments as its first page.</summary>
    private static StubGateway Gateway(params string[] payments) => new StubGateway()
        .OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(CustomerWalletId, "TRY", 0) + "," + AccountJson(MerchantWalletId, "TRY", 0, type: "MerchantWallet") + "]"))
        .OnGet(ListPath, Json(HttpStatusCode.OK, PageJson(null, payments)));

    private static string?[] RowIds(IRenderedComponent<MerchantPayments> page) =>
        [.. page.FindAll("tr[data-testid='payment-row']").Select(row => row.GetAttribute("data-payment-id"))];

    /// <summary>The ids of the rows that contain a button with this test id.</summary>
    private static string?[] RowsWith(IRenderedComponent<MerchantPayments> page, string testId) =>
        [.. page.FindAll($"button[data-testid='{testId}']").Select(button => button.Closest("tr")!.GetAttribute("data-payment-id"))];

    private static string RowStatus(IRenderedComponent<MerchantPayments> page, string id) =>
        page.Find($"tr[data-payment-id='{id}'] [data-testid='row-status']").TextContent;
}
