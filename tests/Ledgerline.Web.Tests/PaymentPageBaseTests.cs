using System.Net;
using System.Text.Json;
using Bunit;
using Ledgerline.Web.Api;
using Ledgerline.Web.Components;
using static Ledgerline.Web.Tests.PageTestSupport;

namespace Ledgerline.Web.Tests;

public class PaymentPageBaseTests
{
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";
    private static readonly string PaymentPath = "/api/payments/" + PaymentId;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task A_second_refresh_while_one_is_running_is_ignored()
    {
        var time = new ManualTimeProvider();
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"))
            .OnGet(PaymentPath, StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Processing")));
        using var context = CreateContext(gateway, "/probe", time: time);
        var page = context.Render<ProbePage>();
        var sending = page.InvokeAsync(() => page.Instance.CreateAsync(JsonSerializer.Deserialize<Payment>(StubGateway.PaymentJson(PaymentId, "Processing"), Web)!));
        for (var tick = 0; tick < 60; tick++) await time.TickAsync(Step);
        await sending;
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(60);

        // Two refreshes in one dispatcher turn, as a fast second click would deliver them. The payment is still Processing,
        // so the first one goes on polling (it is busy at its timer) and the second must not start anything.
        var refreshing = page.InvokeAsync(() => page.Instance.RefreshTwiceAsync());
        await time.WaitUntilArmedAsync();

        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(61);
        time.PendingTimers.ShouldBe(1);
        for (var tick = 0; tick < 60; tick++) await time.TickAsync(Step);
        await refreshing;
        gateway.To(HttpMethod.Get, PaymentPath).Count.ShouldBe(121);
    }

    /// <summary>Exposes the protected members of <see cref="PaymentPageBase"/> the way a page's buttons use them.</summary>
    internal sealed class ProbePage : PaymentPageBase
    {
        private readonly IdempotentAction action = new();

        public Task CreateAsync(Payment payment) => SendAsync(action, (_, _) => Task.FromResult(payment));

        public Task RefreshTwiceAsync() => Task.WhenAll(RefreshAsync(), RefreshAsync());
    }
}
