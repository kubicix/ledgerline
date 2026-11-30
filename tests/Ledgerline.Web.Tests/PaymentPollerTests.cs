using System.Globalization;
using System.Net;
using Ledgerline.Web.Api;

namespace Ledgerline.Web.Tests;

public class PaymentPollerTests
{
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";
    private const string RefundId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e60";
    private const string OtherRefundId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e61";
    private static readonly string PaymentPath = "/api/payments/" + PaymentId;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task Poller_stops_at_final_status()
    {
        var gateway = new StubGateway().OnGet(PaymentPath,
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Processing")),
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Completed")));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Processing"), TestContext.Current.CancellationToken);
        await time.TickAsync(Step);
        await time.TickAsync(Step);
        var result = await polling;

        result.TimedOut.ShouldBeFalse();
        result.Payment.Status.ShouldBe("Completed");
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(2);
        // Nothing is armed and nothing is asked again, however far the clock moves.
        time.PendingTimers.ShouldBe(0);
        time.Advance(TimeSpan.FromMinutes(1));
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("Voided")]
    [InlineData("Compensated")]
    [InlineData("Rejected")]
    [InlineData("Failed")]
    [InlineData("ManualReview")]
    [InlineData("Captured")]
    public async Task Payment_that_is_already_final_is_returned_without_a_request(string status)
    {
        var gateway = new StubGateway();
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var result = await poller.WaitForFinalAsync(PaymentWith(status), TestContext.Current.CancellationToken);

        result.TimedOut.ShouldBeFalse();
        result.Payment.Status.ShouldBe(status);
        gateway.Requests.ShouldBeEmpty();
        time.PendingTimers.ShouldBe(0);
    }

    [Theory]
    [InlineData("Processing")]
    [InlineData("Authorized")]
    [InlineData("Capturing")]
    [InlineData("Voiding")]
    [InlineData("Compensating")]
    public void Statuses_that_are_not_final_keep_the_poller_going(string status) => PaymentPoller.IsFinal(status).ShouldBeFalse();

    [Fact]
    public async Task Poller_asks_every_500_ms_and_gives_up_after_30_seconds_with_the_last_payment()
    {
        var gateway = new StubGateway().OnGet(PaymentPath, StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Capturing")));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Processing"), TestContext.Current.CancellationToken);
        // Just before the limit it is still asking: 59 polls in 29.5 seconds.
        for (var tick = 0; tick < 59; tick++) await time.TickAsync(Step);
        await time.WaitUntilArmedAsync();
        polling.IsCompleted.ShouldBeFalse();
        await time.TickAsync(Step);
        var result = await polling;

        result.TimedOut.ShouldBeTrue();
        result.Payment.Status.ShouldBe("Capturing");
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(60);
        time.PendingTimers.ShouldBe(0);
    }

    [Fact]
    public async Task Server_errors_while_polling_are_retried_within_the_same_budget()
    {
        var gateway = new StubGateway().OnGet(PaymentPath,
            StubGateway.Status(HttpStatusCode.ServiceUnavailable),
            StubGateway.Throw(new HttpRequestException("Connection refused")),
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Completed")));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Processing"), TestContext.Current.CancellationToken);
        for (var tick = 0; tick < 3; tick++) await time.TickAsync(Step);
        var result = await polling;

        result.Payment.Status.ShouldBe("Completed");
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(3);
    }

    [Fact]
    public async Task A_server_error_until_the_limit_times_out_with_the_payment_it_started_from()
    {
        var gateway = new StubGateway().OnGet(PaymentPath, StubGateway.Status(HttpStatusCode.BadGateway));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Processing"), TestContext.Current.CancellationToken);
        for (var tick = 0; tick < 60; tick++) await time.TickAsync(Step);
        var result = await polling;

        result.TimedOut.ShouldBeTrue();
        result.Payment.Status.ShouldBe("Processing");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_client_error_while_polling_is_surfaced(HttpStatusCode status)
    {
        var gateway = new StubGateway().OnGet(PaymentPath, StubGateway.Status(status));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Processing"), TestContext.Current.CancellationToken);
        await time.TickAsync(Step);

        var error = await Should.ThrowAsync<ApiProblemException>(() => polling);
        error.Status.ShouldBe((int)status);
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Cancelling_stops_the_poller_and_disarms_its_timer()
    {
        var gateway = new StubGateway().OnGet(PaymentPath, StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Processing")));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var polling = poller.WaitForFinalAsync(PaymentWith("Processing"), cancellation.Token);
        await time.TickAsync(Step);
        await time.WaitUntilArmedAsync();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => polling);
        time.PendingTimers.ShouldBe(0);
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Poller_does_not_ask_before_the_full_500_ms_have_passed()
    {
        var gateway = new StubGateway().OnGet(PaymentPath, StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Completed")));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Processing"), TestContext.Current.CancellationToken);
        await time.WaitUntilArmedAsync();
        time.Advance(TimeSpan.FromMilliseconds(499));

        gateway.Requests.ShouldBeEmpty();
        polling.IsCompleted.ShouldBeFalse();
        time.Advance(TimeSpan.FromMilliseconds(1));
        (await polling).Payment.Status.ShouldBe("Completed");
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Poller_stops_at_an_extra_stop_status_and_still_runs_on_for_other_statuses()
    {
        var gateway = new StubGateway().OnGet(PaymentPath,
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Capturing")),
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Authorized")));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Capturing"), ["Authorized"], TestContext.Current.CancellationToken);
        await time.TickAsync(Step);
        polling.IsCompleted.ShouldBeFalse();
        await time.TickAsync(Step);
        var result = await polling;

        result.TimedOut.ShouldBeFalse();
        result.Payment.Status.ShouldBe("Authorized");
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(2);
        time.PendingTimers.ShouldBe(0);
    }

    [Fact]
    public async Task A_payment_that_starts_at_an_extra_stop_status_is_returned_without_a_request()
    {
        var gateway = new StubGateway();
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var result = await poller.WaitForFinalAsync(PaymentWith("Authorized"), ["Authorized"], TestContext.Current.CancellationToken);

        result.Payment.Status.ShouldBe("Authorized");
        gateway.Requests.ShouldBeEmpty();
        PaymentPoller.IsFinal("Authorized").ShouldBeFalse();
    }

    [Fact]
    public async Task Without_an_extra_stop_status_an_Authorized_payment_is_polled_to_the_limit()
    {
        var gateway = new StubGateway().OnGet(PaymentPath, StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Authorized")));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);

        var polling = poller.WaitForFinalAsync(PaymentWith("Authorized"), TestContext.Current.CancellationToken);
        for (var tick = 0; tick < 60; tick++) await time.TickAsync(Step);

        (await polling).TimedOut.ShouldBeTrue();
    }

    [Fact]
    public async Task Refund_poll_asks_the_refund_list_until_the_refund_is_not_Processing()
    {
        var refundsPath = $"/api/payments/{PaymentId}/refunds";
        var gateway = new StubGateway().OnGet(refundsPath,
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PageJson(null, StubGateway.RefundJson(RefundId, PaymentId, 250, "Processing"))),
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PageJson(null,
                StubGateway.RefundJson(RefundId, PaymentId, 250, "Completed"), StubGateway.RefundJson(OtherRefundId, PaymentId, 100, "Processing"))));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);
        var started = new Refund(Guid.Parse(RefundId), Guid.Parse(PaymentId), 250, "Processing", null, DateTimeOffset.Parse("2026-11-13T12:00:00Z", CultureInfo.InvariantCulture));

        var polling = poller.WaitForRefundAsync(started, TestContext.Current.CancellationToken);
        await time.TickAsync(Step);
        polling.IsCompleted.ShouldBeFalse();
        await time.TickAsync(Step);
        var result = await polling;

        result.TimedOut.ShouldBeFalse();
        result.Refund.Status.ShouldBe("Completed");
        gateway.To(HttpMethod.Get, refundsPath).Count.ShouldBe(2);
        time.PendingTimers.ShouldBe(0);
    }

    [Fact]
    public async Task Refund_poll_gives_up_after_30_seconds_with_the_last_refund_seen()
    {
        var gateway = new StubGateway().OnGet($"/api/payments/{PaymentId}/refunds",
            StubGateway.Json(HttpStatusCode.OK, StubGateway.PageJson(null, StubGateway.RefundJson(RefundId, PaymentId, 250, "Processing"))));
        var time = new ManualTimeProvider();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), time);
        var started = new Refund(Guid.Parse(RefundId), Guid.Parse(PaymentId), 250, "Processing", null, DateTimeOffset.Parse("2026-11-13T12:00:00Z", CultureInfo.InvariantCulture));

        var polling = poller.WaitForRefundAsync(started, TestContext.Current.CancellationToken);
        for (var tick = 0; tick < 60; tick++) await time.TickAsync(Step);
        var result = await polling;

        result.TimedOut.ShouldBeTrue();
        result.Refund.Status.ShouldBe("Processing");
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("Failed")]
    public async Task A_refund_that_is_already_settled_is_returned_without_a_request(string status)
    {
        var gateway = new StubGateway();
        var poller = new PaymentPoller(LedgerlineApiTests.Client(gateway), new ManualTimeProvider());
        var refund = new Refund(Guid.Parse(RefundId), Guid.Parse(PaymentId), 250, status, null, DateTimeOffset.Parse("2026-11-13T12:00:00Z", CultureInfo.InvariantCulture));

        var result = await poller.WaitForRefundAsync(refund, TestContext.Current.CancellationToken);

        result.Refund.Status.ShouldBe(status);
        gateway.Requests.ShouldBeEmpty();
    }

    private static Payment PaymentWith(string status) => new(Guid.Parse(PaymentId), "TopUp", status, 1250, "TRY", null,
        Guid.Parse("0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90"), null, 0, 0, null, null, null,
        DateTimeOffset.Parse("2026-11-13T10:15:30Z", CultureInfo.InvariantCulture),
        DateTimeOffset.Parse("2026-11-13T10:15:30Z", CultureInfo.InvariantCulture), []);
}
