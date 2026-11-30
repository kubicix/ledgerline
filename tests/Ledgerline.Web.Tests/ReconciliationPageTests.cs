using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages.Admin;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public class ReconciliationPageTests
{
    private const string RunsPath = "/api/reconciliation/runs";

    private static string RunPath(string date) => RunsPath + "/" + date;

    private static StubGateway Gateway() => new StubGateway().OnGet(RunsPath, Json(HttpStatusCode.OK,
        PageJson(null, RunJson("2026-11-13", mismatched: 4), RunJson("2026-11-12", "Completed", matched: 10))));

    [Fact]
    public void Reconciliation_page_lists_mismatches_by_code()
    {
        // The API sorts by code, but the page must not rely on it: codes interleave here, and the groups follow the order
        // the codes are first seen in (not alphabetical, which would start with AmountMismatch).
        var gateway = Gateway()
            .OnGet(RunPath("2026-11-13"), Json(HttpStatusCode.OK, RunJson("2026-11-13", mismatched: 4)))
            .OnGet(RunPath("2026-11-13") + "/items", Json(HttpStatusCode.OK, "[" + string.Join(",",
                ItemJson("LedgerEntryNotAtBank", "pay-1", ledgerAmountMinor: 1000),
                ItemJson("AmountMismatch", "pay-2", bankAmountMinor: 2500, ledgerAmountMinor: 2000),
                ItemJson("LedgerEntryNotAtBank", "pay-3", ledgerAmountMinor: 500),
                ItemJson("BankCaptureNotInLedger", "pay-4", bankAmountMinor: 750, currency: null)) + "]"));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.FindAll("tr[data-testid='run-row']").Count.ShouldBe(2));

        page.Find("tr[data-business-date='2026-11-13'] button[data-testid='run-open']").Click();

        page.WaitForAssertion(() => page.FindAll("[data-testid='code-group']").Count.ShouldBe(3));
        var groups = page.FindAll("[data-testid='code-group']");
        groups.Select(group => group.QuerySelector("[data-testid='code-name']")!.TextContent).ShouldBe(["LedgerEntryNotAtBank", "AmountMismatch", "BankCaptureNotInLedger"]);
        groups.Select(group => group.QuerySelector("[data-testid='code-count']")!.TextContent).ShouldBe(["2", "1", "1"]);
        groups[0].QuerySelectorAll("[data-testid='item-reference']").Select(cell => cell.TextContent).ShouldBe(["pay-1", "pay-3"]);
        groups[0].QuerySelectorAll("[data-testid='item-ledger']").Select(cell => cell.TextContent).ShouldBe(["10.00 TRY", "5.00 TRY"]);
        groups[0].QuerySelectorAll("[data-testid='item-bank']").Select(cell => cell.TextContent).ShouldBe(["-", "-"]);
        groups[1].QuerySelector("[data-testid='item-bank']")!.TextContent.ShouldBe("25.00 TRY");
        groups[1].QuerySelector("[data-testid='item-ledger']")!.TextContent.ShouldBe("20.00 TRY");
        // An amount without a currency is not guessed at: the page says the currency is missing instead of inventing one.
        groups[2].QuerySelector("[data-testid='item-bank']")!.TextContent.ShouldBe("7.50 (no currency)");
        page.Find("[data-testid='run-status']").TextContent.ShouldBe("Completed");
        page.Find("[data-testid='run-mismatched']").TextContent.ShouldBe("4");
        gateway.To(HttpMethod.Get, RunPath("2026-11-13") + "/items").ShouldHaveSingleItem();
    }

    [Fact]
    public void A_run_without_mismatches_says_so()
    {
        var gateway = Gateway()
            .OnGet(RunPath("2026-11-12"), Json(HttpStatusCode.OK, RunJson("2026-11-12", "Completed", matched: 10)))
            .OnGet(RunPath("2026-11-12") + "/items", Json(HttpStatusCode.OK, "[]"));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.Find("tr[data-business-date='2026-11-12'] button[data-testid='run-open']"));
        page.Find("tr[data-business-date='2026-11-12'] button[data-testid='run-open']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='no-items']"));
        page.FindAll("[data-testid='code-group']").ShouldBeEmpty();
        page.Find("[data-testid='run-matched']").TextContent.ShouldBe("10");
    }

    [Fact]
    public void Runs_are_listed_in_the_order_the_api_returns_them_and_load_more_follows_the_cursor()
    {
        var gateway = new StubGateway()
            .OnGet(RunsPath, Json(HttpStatusCode.OK, PageJson("MjAyNi0xMS0xMA", RunJson("2026-11-10"), RunJson("2026-11-13"))))
            .OnGet(RunsPath + "?cursor=MjAyNi0xMS0xMA", Json(HttpStatusCode.OK, PageJson(null, RunJson("2026-11-01"))));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => RunDates(page).ShouldBe(["2026-11-10", "2026-11-13"]));

        page.Find("button[data-testid='load-more']").Click();

        page.WaitForAssertion(() => RunDates(page).ShouldBe(["2026-11-10", "2026-11-13", "2026-11-01"]));
        page.FindAll("button[data-testid='load-more']").ShouldBeEmpty();
    }

    [Fact]
    public void Starting_a_run_posts_the_date_without_an_idempotency_key_then_shows_the_run()
    {
        var gateway = new StubGateway()
            .OnGet(RunsPath, Json(HttpStatusCode.OK, PageJson(null)), Json(HttpStatusCode.OK, PageJson(null, RunJson("2026-11-13", "Running"))))
            .OnPost(RunsPath, Json(HttpStatusCode.Accepted, """{"businessDate":"2026-11-13"}"""))
            .OnGet(RunPath("2026-11-13"), Json(HttpStatusCode.OK, RunJson("2026-11-13", "Running")))
            .OnGet(RunPath("2026-11-13") + "/items", Json(HttpStatusCode.OK, "[]"));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-runs']"));

        page.Find("input[name='business-date']").Change("2026-11-13");
        page.Find("button[data-testid='run-start']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='run-status']").TextContent.ShouldBe("Running"));
        var post = gateway.To(HttpMethod.Post, RunsPath).ShouldHaveSingleItem();
        post.Body.ShouldBe("""{"businessDate":"2026-11-13"}""");
        post.IdempotencyKey.ShouldBeNull();
        post.Authorization.ShouldBe("Bearer access-of-sid-1");
        RunDates(page).ShouldBe(["2026-11-13"]);
    }

    [Fact]
    public void A_run_that_is_accepted_but_not_started_yet_shows_a_note_and_no_error()
    {
        // POST answers 202 and schedules the run; the run row exists only once the job has fired, so the first GET can be a 404.
        var gateway = new StubGateway()
            .OnGet(RunsPath, Json(HttpStatusCode.OK, PageJson(null)), Json(HttpStatusCode.OK, PageJson(null)))
            .OnPost(RunsPath, Json(HttpStatusCode.Accepted, """{"businessDate":"2026-11-13"}"""))
            .OnGet(RunPath("2026-11-13"), Problem(HttpStatusCode.NotFound,
                """{"type":"urn:ledgerline:problem:not-found","title":"Not found","status":404}"""));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-runs']"));

        page.Find("input[name='business-date']").Change("2026-11-13");
        page.Find("button[data-testid='run-start']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='run-accepted']").TextContent.ShouldContain("2026-11-13"));
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        page.FindAll("[data-testid='run-status']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, RunsPath).Count.ShouldBe(2);
    }

    [Fact]
    public void Refresh_reloads_the_run_list()
    {
        var gateway = new StubGateway()
            .OnGet(RunsPath, Json(HttpStatusCode.OK, PageJson(null)), Json(HttpStatusCode.OK, PageJson(null, RunJson("2026-11-13", "Running"))));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-runs']"));

        page.Find("button[data-testid='runs-refresh']").Click();

        page.WaitForAssertion(() => RunDates(page).ShouldBe(["2026-11-13"]));
        gateway.To(HttpMethod.Get, RunsPath).Count.ShouldBe(2);
    }

    [Fact]
    public void A_date_the_api_rejects_is_shown_as_the_apis_problem()
    {
        var gateway = new StubGateway()
            .OnGet(RunsPath, Json(HttpStatusCode.OK, PageJson(null)))
            .OnPost(RunsPath, Problem(HttpStatusCode.BadRequest,
                """{"type":"urn:ledgerline:problem:validation-failed","title":"Validation failed","status":400,"errors":{"businessDate":["Use a business date as yyyy-MM-dd."]}}"""));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-runs']"));

        page.Find("button[data-testid='run-start']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Validation failed"));
        page.Find("[data-testid='problem-field']").TextContent.ShouldContain("yyyy-MM-dd");
        gateway.To(HttpMethod.Post, RunsPath).ShouldHaveSingleItem().Body.ShouldBe("""{"businessDate":null}""");
        page.FindAll("[data-testid='phase2-not-deployed']").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_503_from_the_gateway_says_phase_2_is_not_deployed(bool gatewayProblemBody)
    {
        // The gateway answers a Phase 2 route without a running service with 503: a problem body when the proxy failed to
        // connect, an empty body when the cluster has no healthy destination left. The page keys on the status only.
        var unavailable = gatewayProblemBody
            ? Problem(HttpStatusCode.ServiceUnavailable, """{"title":"Upstream unavailable","status":503}""")
            : Status(HttpStatusCode.ServiceUnavailable);
        var gateway = new StubGateway().OnGet(RunsPath, unavailable);
        using var context = CreateContext(gateway, "/admin/reconciliation");

        var page = context.Render<Reconciliation>();

        page.WaitForAssertion(() => page.Find("[data-testid='phase2-not-deployed']").TextContent.ShouldContain("Phase 2 is not deployed"));
        page.Find("[data-testid='phase2-not-deployed']").TextContent.ShouldContain("phase2");
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
        page.FindAll("button[data-testid='run-start']").ShouldBeEmpty();
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void A_503_when_starting_a_run_says_the_same()
    {
        var gateway = new StubGateway()
            .OnGet(RunsPath, Json(HttpStatusCode.OK, PageJson(null)))
            .OnPost(RunsPath, Status(HttpStatusCode.ServiceUnavailable));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.Find("[data-testid='no-runs']"));

        page.Find("input[name='business-date']").Change("2026-11-13");
        page.Find("button[data-testid='run-start']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='phase2-not-deployed']"));
        page.FindAll("[data-testid='problem']").ShouldBeEmpty();
    }

    [Fact]
    public void A_503_when_opening_a_run_says_the_same_and_check_again_asks_again()
    {
        var gateway = new StubGateway()
            .OnGet(RunsPath, Json(HttpStatusCode.OK, PageJson(null, RunJson("2026-11-13"))))
            .OnGet(RunPath("2026-11-13"), Status(HttpStatusCode.ServiceUnavailable));
        using var context = CreateContext(gateway, "/admin/reconciliation");
        var page = context.Render<Reconciliation>();
        page.WaitForAssertion(() => page.Find("tr[data-business-date='2026-11-13'] button[data-testid='run-open']"));
        page.Find("tr[data-business-date='2026-11-13'] button[data-testid='run-open']").Click();
        page.WaitForAssertion(() => page.Find("[data-testid='phase2-not-deployed']"));

        page.Find("button[data-testid='check-again']").Click();

        page.WaitForAssertion(() => page.FindAll("tr[data-testid='run-row']").Count.ShouldBe(1));
        page.FindAll("[data-testid='phase2-not-deployed']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, RunsPath).Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Forbidden")]
    [InlineData(HttpStatusCode.BadGateway, "Request failed")]
    [InlineData(HttpStatusCode.GatewayTimeout, "Request failed")]
    public void Other_failures_are_shown_as_ordinary_problems(HttpStatusCode status, string title)
    {
        using var context = CreateContext(new StubGateway().OnGet(RunsPath, Status(status)), "/admin/reconciliation");

        var page = context.Render<Reconciliation>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe(title));
        page.FindAll("[data-testid='phase2-not-deployed']").ShouldBeEmpty();
    }

    [Fact]
    public void Reconciliation_with_an_ended_session_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/admin/reconciliation", tokens: new FakeTokenProvider(_ => null));

        var page = context.Render<Reconciliation>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fadmin%2Freconciliation");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    private static string[] RunDates(IRenderedComponent<Reconciliation> page) =>
        [.. page.FindAll("tr[data-testid='run-row']").Select(row => row.GetAttribute("data-business-date")!)];
}
