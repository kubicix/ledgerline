using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public class PaymentDetailPageTests
{
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";
    private const string RefundId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e60";
    private const string OtherRefundId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e61";
    private static readonly string PaymentPath = "/api/payments/" + PaymentId;
    private static readonly string RefundsPath = PaymentPath + "/refunds";

    [Fact]
    public void Detail_renders_timeline_in_order()
    {
        // Not in time order on purpose: the page shows the entries as the API returns them.
        var payment = MerchantPaymentJson(PaymentId, "Authorized", timeline:
        [
            ("LedgerReserve", "Succeeded", "2026-11-13T10:15:31.020Z"),
            ("RiskCheck", "Succeeded", "2026-11-13T10:15:30.400Z"),
            ("BankAuthorize", "Started", "2026-11-13T10:15:29.000Z"),
            ("RiskCheck", "Succeeded", "2026-11-13T10:15:30.400Z")
        ]);
        using var context = CreateContext(Gateway(payment), "/payments/" + PaymentId);

        var page = Render(context);

        page.WaitForAssertion(() => page.FindAll("[data-testid='timeline-entry']").Count.ShouldBe(4));
        page.FindAll("[data-testid='timeline-entry']").Select(entry => entry.QuerySelector("[data-testid='timeline-step']")!.TextContent)
            .ShouldBe(["LedgerReserve", "RiskCheck", "BankAuthorize", "RiskCheck"]);
        var first = page.FindAll("[data-testid='timeline-entry']")[0];
        first.QuerySelector("[data-testid='timeline-outcome']")!.TextContent.ShouldBe("Succeeded");
        first.QuerySelector("[data-testid='timeline-at']")!.TextContent.ShouldBe("2026-11-13 10:15:31.020 UTC");
    }

    [Fact]
    public void Detail_shows_a_timeline_row_with_step_None_as_outcome_and_time_only()
    {
        // A refund row: the API's step is the literal "None" (payments spec section 2).
        var payment = MerchantPaymentJson(PaymentId, "Captured", timeline:
        [
            ("BankCapture", "Succeeded", "2026-11-13T10:15:29.000Z"),
            ("None", "RefundStarted", "2026-11-13T10:15:30.400Z")
        ]);
        using var context = CreateContext(Gateway(payment), "/payments/" + PaymentId);

        var page = Render(context);

        page.WaitForAssertion(() => page.FindAll("[data-testid='timeline-entry']").Count.ShouldBe(2));
        var refundRow = page.FindAll("[data-testid='timeline-entry']")[1];
        refundRow.TextContent.ShouldNotContain("None");
        refundRow.QuerySelector("[data-testid='timeline-outcome']")!.TextContent.ShouldBe("RefundStarted");
        refundRow.QuerySelector("[data-testid='timeline-at']")!.TextContent.ShouldBe("2026-11-13 10:15:30.400 UTC");
        page.FindAll("[data-testid='timeline-entry']")[0].QuerySelector("[data-testid='timeline-step']")!.TextContent.ShouldBe("BankCapture");
    }

    [Fact]
    public void Detail_shows_the_payment_fields_with_money_in_major_units_and_times_in_utc()
    {
        var payment = MerchantPaymentJson(PaymentId, "Captured", 10050, capturedMinor: 7525, refundedMinor: 5,
            authorizationExpiresAt: "2026-11-20T10:15:31Z", createdAt: "2026-11-13T13:15:30+03:00", failureReason: "Capture was partial.");
        using var context = CreateContext(Gateway(payment), "/payments/" + PaymentId);

        var page = Render(context);

        page.WaitForAssertion(() => page.Find("[data-testid='detail-status']").TextContent.ShouldBe("Captured"));
        page.Find("[data-testid='detail-kind']").TextContent.ShouldBe("MerchantPayment");
        page.Find("[data-testid='detail-amount']").TextContent.ShouldBe("100.50 TRY");
        page.Find("[data-testid='detail-capture-mode']").TextContent.ShouldBe("Manual");
        page.Find("[data-testid='detail-captured']").TextContent.ShouldBe("75.25 TRY");
        page.Find("[data-testid='detail-refunded']").TextContent.ShouldBe("0.05 TRY");
        page.Find("[data-testid='detail-failure-reason']").TextContent.ShouldBe("Capture was partial.");
        page.Find("[data-testid='detail-authorization-expires']").TextContent.ShouldBe("2026-11-20 10:15:31 UTC");
        page.Find("[data-testid='detail-created']").TextContent.ShouldBe("2026-11-13 10:15:30 UTC");
        page.Find("[data-testid='detail-updated']").TextContent.ShouldBe("2026-11-13 10:15:31 UTC");
        page.Find("[data-testid='detail-source']").TextContent.ShouldBe(CustomerWalletId);
        page.Find("[data-testid='detail-destination']").TextContent.ShouldBe(MerchantWalletId);
    }

    [Fact]
    public void Detail_shows_reconciledAt_only_when_the_api_gives_one()
    {
        using var reconciled = CreateContext(Gateway(MerchantPaymentJson(PaymentId, "Completed", reconciledAt: "2026-11-14T01:00:00Z")), "/payments/" + PaymentId);
        var withValue = Render(reconciled);
        withValue.WaitForAssertion(() => withValue.Find("[data-testid='detail-reconciled-at']").TextContent.ShouldBe("2026-11-14 01:00:00 UTC"));

        using var open = CreateContext(Gateway(MerchantPaymentJson(PaymentId, "Completed")), "/payments/" + PaymentId);
        var without = Render(open);
        without.WaitForAssertion(() => without.Find("[data-testid='detail-status']"));
        without.FindAll("[data-testid='detail-reconciled-at']").ShouldBeEmpty();
        without.FindAll("[data-testid='detail-authorization-expires']").ShouldBeEmpty();
        without.FindAll("[data-testid='detail-failure-reason']").ShouldBeEmpty();
    }

    [Fact]
    public void Detail_lists_the_refunds_in_the_order_the_api_gives_them_and_loads_more()
    {
        var gateway = Gateway(MerchantPaymentJson(PaymentId, "Captured", 10000, 10000, 2500), PageJson("c+1=",
                RefundJson(RefundId, PaymentId, 2500, "Completed"), RefundJson(OtherRefundId, PaymentId, 1000, "Failed", "The bank refused the refund.")))
            .OnGet(RefundsPath + "?cursor=c%2B1%3D", Json(HttpStatusCode.OK, PageJson(null, RefundJson("0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e62", PaymentId, 100, "Processing"))));
        using var context = CreateContext(gateway, "/payments/" + PaymentId);
        var page = Render(context);
        page.WaitForAssertion(() => page.FindAll("[data-testid='refund-row']").Count.ShouldBe(2));

        page.FindAll("[data-testid='refund-row'] [data-testid='refund-amount']").Select(cell => cell.TextContent).ShouldBe(["25.00 TRY", "10.00 TRY"]);
        page.FindAll("[data-testid='refund-row'] [data-testid='refund-status']").Select(cell => cell.TextContent).ShouldBe(["Completed", "Failed"]);
        page.FindAll("[data-testid='refund-row']")[1].TextContent.ShouldContain("The bank refused the refund.");
        page.Find("[data-testid='refund-row'] [data-testid='refund-created']").TextContent.ShouldBe("2026-11-13 12:00:00 UTC");
        page.Find("button[data-testid='load-more-refunds']").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid='refund-row']").Count.ShouldBe(3));
        page.FindAll("button[data-testid='load-more-refunds']").ShouldBeEmpty();
    }

    [Fact]
    public void Detail_says_so_when_there_are_no_refunds()
    {
        using var context = CreateContext(Gateway(MerchantPaymentJson(PaymentId, "Authorized")), "/payments/" + PaymentId);

        var page = Render(context);

        page.WaitForAssertion(() => page.Find("[data-testid='no-refunds']"));
        page.FindAll("[data-testid='refund-row']").ShouldBeEmpty();
    }

    [Fact]
    public void Detail_shows_the_problem_for_a_payment_that_is_not_found_and_nothing_else()
    {
        var gateway = new StubGateway()
            .OnGet(PaymentPath, Problem(HttpStatusCode.NotFound,
                """{"type":"urn:ledgerline:problem:not-found","title":"Not found","status":404,"detail":"The account or payment was not found."}"""))
            .OnGet(RefundsPath, Json(HttpStatusCode.OK, PageJson(null)));
        using var context = CreateContext(gateway, "/payments/" + PaymentId);

        var page = Render(context);

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Not found"));
        page.FindAll("[data-testid='detail-status']").ShouldBeEmpty();
        page.FindAll("[data-testid='timeline-entry']").ShouldBeEmpty();
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Reload_reads_the_payment_and_its_refunds_again()
    {
        var gateway = new StubGateway()
            .OnGet(PaymentPath, Json(HttpStatusCode.OK, MerchantPaymentJson(PaymentId, "Capturing")), Json(HttpStatusCode.OK, MerchantPaymentJson(PaymentId, "Captured", 10000, 10000)))
            .OnGet(RefundsPath, Json(HttpStatusCode.OK, PageJson(null)));
        using var context = CreateContext(gateway, "/payments/" + PaymentId);
        var page = Render(context);
        page.WaitForAssertion(() => page.Find("[data-testid='detail-status']").TextContent.ShouldBe("Capturing"));

        page.Find("button[data-testid='reload']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='detail-status']").TextContent.ShouldBe("Captured"));
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(2);
        gateway.To(HttpMethod.Get, RefundsPath).Count.ShouldBe(2);
    }

    [Fact]
    public void A_failed_reload_shows_the_problem_and_keeps_the_page_and_the_reload_button()
    {
        var gateway = new StubGateway()
            .OnGet(PaymentPath, Json(HttpStatusCode.OK, MerchantPaymentJson(PaymentId, "Capturing")), Status(HttpStatusCode.BadGateway))
            .OnGet(RefundsPath, Json(HttpStatusCode.OK, PageJson(null)));
        using var context = CreateContext(gateway, "/payments/" + PaymentId);
        var page = Render(context);
        page.WaitForAssertion(() => page.Find("[data-testid='detail-status']").TextContent.ShouldBe("Capturing"));

        page.Find("button[data-testid='reload']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));
        page.Find("[data-testid='detail-status']").TextContent.ShouldBe("Capturing");
        page.Find("button[data-testid='reload']");
    }

    [Fact]
    public void A_first_load_that_fails_shows_the_problem_and_a_Reload_button_that_loads_the_payment()
    {
        var gateway = new StubGateway()
            .OnGet(PaymentPath, Status(HttpStatusCode.BadGateway), Json(HttpStatusCode.OK, MerchantPaymentJson(PaymentId, "Captured", 10000, 10000)))
            .OnGet(RefundsPath, Json(HttpStatusCode.OK, PageJson(null)));
        using var context = CreateContext(gateway, "/payments/" + PaymentId);
        var page = Render(context);
        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));
        page.FindAll("[data-testid='detail-status']").ShouldBeEmpty();

        page.Find("button[data-testid='reload']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='detail-status']").TextContent.ShouldBe("Captured"));
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        page.Find("button[data-testid='reload']");
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(2);
    }

    [Fact]
    public void A_late_answer_for_the_previous_payment_does_not_replace_the_one_now_shown()
    {
        var otherId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e51";
        var otherPath = "/api/payments/" + otherId;
        var release = new TaskCompletionSource();
        var gateway = new StubGateway()
            .OnGet(PaymentPath, Json(HttpStatusCode.OK, MerchantPaymentJson(PaymentId, "Authorized")))
            .Hold(HttpMethod.Get, PaymentPath, release.Task)
            .OnGet(RefundsPath, Json(HttpStatusCode.OK, PageJson(null, RefundJson(RefundId, PaymentId, 2500, "Completed"))))
            .OnGet(otherPath, Json(HttpStatusCode.OK, MerchantPaymentJson(otherId, "Voided")))
            .OnGet(otherPath + "/refunds", Json(HttpStatusCode.OK, PageJson(null)));
        using var context = CreateContext(gateway, "/payments/" + PaymentId);
        var page = Render(context);
        page.WaitForAssertion(() => gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(1));

        // The route moves to another payment while the first one is still loading, and that one finishes first.
        page.Render(parameters => parameters.Add(component => component.Id, Guid.Parse(otherId)));
        page.WaitForAssertion(() => page.Find("[data-testid='no-refunds']"));
        page.Find("[data-testid='detail-id']").TextContent.ShouldBe(otherId);
        var rendersBefore = page.RenderCount;
        release.SetResult();
        // First the stub reports that the late answer was handed back; the first load then ends and the page re-renders.
        // By then it must have changed nothing.
        page.WaitForAssertion(() => gateway.Returned(HttpMethod.Get, PaymentPath).ShouldBe(1));
        page.WaitForAssertion(() => page.RenderCount.ShouldBeGreaterThan(rendersBefore));

        page.Find("[data-testid='detail-id']").TextContent.ShouldBe(otherId);
        page.Find("[data-testid='detail-status']").TextContent.ShouldBe("Voided");
        page.FindAll("[data-testid='refund-row']").ShouldBeEmpty();
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, RefundsPath).ShouldBeEmpty();
    }

    [Fact]
    public void Two_overlapping_loads_of_the_same_payment_show_each_refund_once()
    {
        var otherId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e51";
        var otherPath = "/api/payments/" + otherId;
        var release = new TaskCompletionSource();
        // The first request for the payment is held; the second (after a trip to another payment and back) is not.
        var gateway = new StubGateway()
            .OnGet(PaymentPath, Json(HttpStatusCode.OK, MerchantPaymentJson(PaymentId, "Captured", 10000, 10000, 2500)))
            .Hold(HttpMethod.Get, PaymentPath, release.Task, Task.CompletedTask)
            .OnGet(RefundsPath, Json(HttpStatusCode.OK, PageJson(null, RefundJson(RefundId, PaymentId, 2500, "Completed"))))
            .OnGet(otherPath, Json(HttpStatusCode.OK, MerchantPaymentJson(otherId, "Voided")))
            .OnGet(otherPath + "/refunds", Json(HttpStatusCode.OK, PageJson(null)));
        using var context = CreateContext(gateway, "/payments/" + PaymentId);
        var page = Render(context);
        page.WaitForAssertion(() => gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(1));
        page.Render(parameters => parameters.Add(component => component.Id, Guid.Parse(otherId)));
        page.WaitForAssertion(() => page.Find("[data-testid='detail-id']").TextContent.ShouldBe(otherId));
        page.Render(parameters => parameters.Add(component => component.Id, Guid.Parse(PaymentId)));
        page.WaitForAssertion(() => page.FindAll("[data-testid='refund-row']").Count.ShouldBe(1));
        var rendersBefore = page.RenderCount;

        release.SetResult();
        page.WaitForAssertion(() => gateway.Returned(HttpMethod.Get, PaymentPath).ShouldBe(2));
        page.WaitForAssertion(() => page.RenderCount.ShouldBeGreaterThan(rendersBefore));

        page.FindAll("[data-testid='refund-row']").Count.ShouldBe(1);
        gateway.To(HttpMethod.Get, RefundsPath).ShouldHaveSingleItem();
    }

    [Fact]
    public void Detail_with_an_ended_session_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/payments/" + PaymentId, tokens: new FakeTokenProvider(_ => null));

        var page = Render(context);

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fpayments%2F" + PaymentId);
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    private static IRenderedComponent<PaymentDetail> Render(BunitContext context) =>
        context.Render<PaymentDetail>(parameters => parameters.Add(page => page.Id, Guid.Parse(PaymentId)));

    /// <summary>A gateway with the payment and, by default, no refunds.</summary>
    private static StubGateway Gateway(string payment, string? refundsPage = null) => new StubGateway()
        .OnGet(PaymentPath, Json(HttpStatusCode.OK, payment))
        .OnGet(RefundsPath, Json(HttpStatusCode.OK, refundsPage ?? PageJson(null)));
}
