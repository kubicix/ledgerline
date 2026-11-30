using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;

namespace Ledgerline.Web.Tests;

public class TransferPageTests
{
    private const string FromId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90";
    private const string OtherId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e91";
    private const string ToId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e99";
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";
    private static readonly string PaymentPath = "/api/payments/" + PaymentId;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task Transfer_shows_failure_reason_when_Failed()
    {
        var time = new ManualTimeProvider();
        var gateway = Gateway(StubGateway.Json(HttpStatusCode.OK,
            StubGateway.PaymentJson(PaymentId, "Failed", 500, "EUR", "Transfer", FromId, ToId, "Insufficient funds.")));
        using var context = CreateContext(gateway, "/transfer", time: time);
        var page = context.Render<Transfer>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='destination']").Change(ToId);
        page.Find("input[name='amount']").Change("5");
        page.Find("form").Submit();
        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Processing"));
        await time.TickAsync(Step);

        page.WaitForAssertion(() => page.Find("[data-testid='status']").TextContent.ShouldBe("Failed"));
        page.Find("[data-testid='failure-reason']").TextContent.ShouldContain("Insufficient funds.");
        page.Find("[data-testid='payment-amount']").TextContent.ShouldBe("5.00 EUR");
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        page.FindAll("[data-testid='in-progress']").ShouldBeEmpty();
        time.PendingTimers.ShouldBe(0);
    }

    [Fact]
    public void Transfer_posts_the_picked_wallet_the_destination_and_the_wallet_currency_with_a_key()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK,
                "[" + StubGateway.AccountJson(FromId, "TRY", 0) + "," + StubGateway.AccountJson(OtherId, "EUR", 0) + "]"))
            .OnPost("/api/transfers", StubGateway.Json(HttpStatusCode.Accepted,
                StubGateway.PaymentJson(PaymentId, "Processing", 250, "EUR", "Transfer", OtherId, ToId)));
        using var context = CreateContext(gateway, "/transfer", time: new ManualTimeProvider());
        var page = context.Render<Transfer>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("select[name='wallet']").Change(OtherId);
        page.Find("input[name='destination']").Change("  " + ToId + "  ");
        page.Find("input[name='amount']").Change("2.5");
        page.Find("form").Submit();

        page.WaitForAssertion(() => gateway.To(HttpMethod.Post, "/api/transfers").Count.ShouldBe(1));
        var post = gateway.To(HttpMethod.Post, "/api/transfers")[0];
        post.Body.ShouldBe($$"""{"fromAccountId":"{{OtherId}}","toAccountId":"{{ToId}}","amountMinor":250,"currency":"EUR"}""");
        post.IdempotencyKey.ShouldNotBeNull();
        post.Authorization.ShouldBe("Bearer access-of-sid-1");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    public void Transfer_without_a_readable_destination_sends_nothing(string destination)
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/transfer", time: new ManualTimeProvider());
        var page = context.Render<Transfer>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='destination']").Change(destination);
        page.Find("input[name='amount']").Change("5");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='destination-error']").TextContent.ShouldContain("wallet id"));
        gateway.To(HttpMethod.Post, "/api/transfers").ShouldBeEmpty();
    }

    [Fact]
    public void Transfer_with_an_amount_that_cannot_be_read_sends_nothing()
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/transfer", time: new ManualTimeProvider());
        var page = context.Render<Transfer>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='destination']").Change(ToId);
        page.Find("input[name='amount']").Change("1.005");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='amount-error']"));
        gateway.To(HttpMethod.Post, "/api/transfers").ShouldBeEmpty();
    }

    [Fact]
    public void Transfer_shows_the_not_found_problem_for_an_unknown_destination()
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(FromId, "EUR", 0) + "]"))
            .OnPost("/api/transfers", StubGateway.Problem(HttpStatusCode.NotFound,
                """{"type":"urn:ledgerline:problem:not-found","title":"Not found","status":404,"detail":"The account or payment was not found."}"""));
        using var context = CreateContext(gateway, "/transfer", time: new ManualTimeProvider());
        var page = context.Render<Transfer>();
        page.WaitForAssertion(() => page.Find("select[name='wallet']"));

        page.Find("input[name='destination']").Change(ToId);
        page.Find("input[name='amount']").Change("5");
        page.Find("form").Submit();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Not found"));
        page.FindAll("[data-testid='payment-status']").ShouldBeEmpty();
    }

    /// <summary>A gateway with one EUR wallet, a POST that answers 202 Processing, and the given answers for the payment.</summary>
    private static StubGateway Gateway(params Func<HttpResponseMessage>[] paymentAnswers)
    {
        var gateway = new StubGateway()
            .OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(FromId, "EUR", 0) + "]"))
            .OnPost("/api/transfers", StubGateway.Json(HttpStatusCode.Accepted,
                StubGateway.PaymentJson(PaymentId, "Processing", 500, "EUR", "Transfer", FromId, ToId)));
        return paymentAnswers.Length == 0 ? gateway : gateway.OnGet(PaymentPath, paymentAnswers);
    }
}
