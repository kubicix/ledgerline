using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages.Admin;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public class AdminAccountsPageTests
{
    private const string AccountId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90";
    private const string OtherAccountId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e91";
    private const string TrialPath = "/api/ledger/trial-balance";

    private static string AccountPath(string id) => "/api/accounts/" + id;

    private static string AccountWithStatus(string id, string status) =>
        AccountJson(id, "TRY", 12_345, 500).Replace("\"status\":\"Active\"", $"\"status\":\"{status}\"", StringComparison.Ordinal);

    private static string TrialBalance(long sumMinor = 0) =>
        $$"""{"asOf":"2026-11-13T10:20:00Z","currencies":[{"currency":"EUR","sumOfBalancesMinor":{{sumMinor}},"accounts":3,"journalEntries":12},{"currency":"TRY","sumOfBalancesMinor":0,"accounts":42,"journalEntries":1310}]}""";

    private static StubGateway Gateway() => new StubGateway().OnGet(TrialPath, Json(HttpStatusCode.OK, TrialBalance()));

    private static void Lookup(IRenderedComponent<Accounts> page, string id)
    {
        page.Find("input[name='account-id']").Change(id);
        page.Find("button[data-testid='account-lookup']").Click();
    }

    [Fact]
    public void The_trial_balance_is_shown_as_the_api_returns_it_and_refresh_asks_again()
    {
        var gateway = new StubGateway().OnGet(TrialPath, Json(HttpStatusCode.OK, TrialBalance(-250)), Json(HttpStatusCode.OK, TrialBalance(0)));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();

        page.WaitForAssertion(() => page.FindAll("tr[data-testid='trial-row']").Count.ShouldBe(2));

        var rows = page.FindAll("tr[data-testid='trial-row']");
        rows.Select(row => row.QuerySelector("[data-testid='trial-currency']")!.TextContent).ShouldBe(["EUR", "TRY"]);
        // The sum is printed, not judged: a non-zero sum gets no verdict from the page.
        rows[0].QuerySelector("[data-testid='trial-sum']")!.TextContent.ShouldBe("-2.50 EUR");
        rows[0].QuerySelector("[data-testid='trial-accounts']")!.TextContent.ShouldBe("3");
        rows[0].QuerySelector("[data-testid='trial-entries']")!.TextContent.ShouldBe("12");
        rows[1].QuerySelector("[data-testid='trial-sum']")!.TextContent.ShouldBe("0.00 TRY");
        page.Find("[data-testid='trial-as-of']").TextContent.ShouldBe("2026-11-13 10:20:00 UTC");

        page.Find("button[data-testid='trial-refresh']").Click();

        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row'] [data-testid='trial-sum']").TextContent.ShouldBe("0.00 EUR"));
        gateway.To(HttpMethod.Get, TrialPath).Count.ShouldBe(2);
    }

    [Fact]
    public void Looking_up_an_account_shows_it_with_amounts_in_major_units()
    {
        var gateway = Gateway().OnGet(AccountPath(AccountId), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Active")));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));

        Lookup(page, " " + AccountId + " ");

        page.WaitForAssertion(() => page.Find("[data-testid='account-id']").TextContent.ShouldBe(AccountId));
        page.Find("[data-testid='account-status']").TextContent.ShouldBe("Active");
        page.Find("[data-testid='account-balance']").TextContent.ShouldBe("123.45 TRY");
        page.Find("[data-testid='account-held']").TextContent.ShouldBe("5.00 TRY");
        page.Find("[data-testid='account-type']").TextContent.ShouldBe("CustomerWallet");
        gateway.To(HttpMethod.Get, AccountPath(AccountId)).ShouldHaveSingleItem().Authorization.ShouldBe("Bearer access-of-sid-1");
    }

    [Fact]
    public void Freeze_posts_without_a_body_with_an_idempotency_key_then_shows_the_new_status()
    {
        var gateway = Gateway()
            .OnGet(AccountPath(AccountId), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Active")), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Frozen")))
            .OnPost(AccountPath(AccountId) + "/freeze", Status(HttpStatusCode.NoContent));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));
        Lookup(page, AccountId);
        page.WaitForAssertion(() => page.Find("button[data-testid='freeze']"));
        page.FindAll("button[data-testid='unfreeze']").ShouldBeEmpty();

        page.Find("button[data-testid='freeze']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='account-status']").TextContent.ShouldBe("Frozen"));
        var post = gateway.To(HttpMethod.Post, AccountPath(AccountId) + "/freeze").ShouldHaveSingleItem();
        post.Body.ShouldBeNull();
        post.IdempotencyKey.ShouldNotBeNullOrWhiteSpace();
        post.Authorization.ShouldBe("Bearer access-of-sid-1");
        page.Find("button[data-testid='unfreeze']");
        page.FindAll("button[data-testid='freeze']").ShouldBeEmpty();
    }

    [Fact]
    public void Unfreeze_posts_to_its_own_route_with_its_own_key()
    {
        var gateway = Gateway()
            .OnGet(AccountPath(AccountId), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Frozen")), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Active")))
            .OnPost(AccountPath(AccountId) + "/unfreeze", Status(HttpStatusCode.NoContent));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));
        Lookup(page, AccountId);
        page.WaitForAssertion(() => page.Find("button[data-testid='unfreeze']"));

        page.Find("button[data-testid='unfreeze']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='account-status']").TextContent.ShouldBe("Active"));
        var post = gateway.To(HttpMethod.Post, AccountPath(AccountId) + "/unfreeze").ShouldHaveSingleItem();
        post.Body.ShouldBeNull();
        post.IdempotencyKey.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void A_retry_of_a_failed_freeze_keeps_its_key()
    {
        var gateway = Gateway()
            .OnGet(AccountPath(AccountId), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Active")))
            .OnPost(AccountPath(AccountId) + "/freeze", Status(HttpStatusCode.ServiceUnavailable), Status(HttpStatusCode.NoContent));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));
        Lookup(page, AccountId);
        page.WaitForAssertion(() => page.Find("button[data-testid='freeze']"));

        page.Find("button[data-testid='freeze']").Click();
        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));
        page.Find("button[data-testid='freeze']").Click();

        page.WaitForAssertion(() => gateway.To(HttpMethod.Post, AccountPath(AccountId) + "/freeze").Count.ShouldBe(2));
        var keys = gateway.To(HttpMethod.Post, AccountPath(AccountId) + "/freeze").Select(request => request.IdempotencyKey).ToArray();
        keys[1].ShouldNotBeNullOrWhiteSpace();
        keys[1].ShouldBe(keys[0]);
    }

    [Fact]
    public void A_key_left_pending_by_a_failed_freeze_is_not_reused_for_another_account()
    {
        var gateway = Gateway()
            .OnGet(AccountPath(AccountId), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Active")))
            .OnGet(AccountPath(OtherAccountId), Json(HttpStatusCode.OK, AccountWithStatus(OtherAccountId, "Active")))
            .OnPost(AccountPath(AccountId) + "/freeze", Status(HttpStatusCode.ServiceUnavailable))
            .OnPost(AccountPath(OtherAccountId) + "/freeze", Status(HttpStatusCode.NoContent));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));
        Lookup(page, AccountId);
        page.WaitForAssertion(() => page.Find("button[data-testid='freeze']"));
        page.Find("button[data-testid='freeze']").Click();
        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));

        Lookup(page, OtherAccountId);
        page.WaitForAssertion(() => page.Find("[data-testid='account-id']").TextContent.ShouldBe(OtherAccountId));
        page.Find("button[data-testid='freeze']").Click();

        page.WaitForAssertion(() => gateway.To(HttpMethod.Post, AccountPath(OtherAccountId) + "/freeze").Count.ShouldBe(1));
        var failedKey = gateway.To(HttpMethod.Post, AccountPath(AccountId) + "/freeze").Single().IdempotencyKey;
        gateway.To(HttpMethod.Post, AccountPath(OtherAccountId) + "/freeze").Single().IdempotencyKey.ShouldNotBe(failedKey);
    }

    [Fact]
    public void A_refused_freeze_shows_the_problem_and_keeps_the_account()
    {
        var gateway = Gateway()
            .OnGet(AccountPath(AccountId), Json(HttpStatusCode.OK, AccountWithStatus(AccountId, "Active")))
            .OnPost(AccountPath(AccountId) + "/freeze", Problem(HttpStatusCode.Conflict,
                """{"type":"urn:ledgerline:problem:invalid-state","title":"Invalid state","status":409,"detail":"System accounts cannot be frozen or unfrozen."}"""));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));
        Lookup(page, AccountId);
        page.WaitForAssertion(() => page.Find("button[data-testid='freeze']"));
        page.Find("button[data-testid='freeze']").Click();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-detail']").TextContent.ShouldContain("System accounts"));
        page.Find("[data-testid='account-status']").TextContent.ShouldBe("Active");
    }

    [Fact]
    public void Text_that_is_not_an_account_id_sends_nothing()
    {
        var gateway = Gateway();
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));

        Lookup(page, "not-a-guid");

        page.Find("[data-testid='account-id-error']");
        gateway.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public void An_unknown_account_shows_the_problem_and_no_account()
    {
        var gateway = Gateway().OnGet(AccountPath(AccountId), Problem(HttpStatusCode.NotFound,
            """{"type":"urn:ledgerline:problem:not-found","title":"Not found","status":404,"detail":"The account was not found."}"""));
        using var context = CreateContext(gateway, "/admin/accounts");
        var page = context.Render<Accounts>();
        page.WaitForAssertion(() => page.Find("tr[data-testid='trial-row']"));

        Lookup(page, AccountId);

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Not found"));
        page.FindAll("[data-testid='account']").ShouldBeEmpty();
    }

    [Fact]
    public void A_403_for_the_trial_balance_is_shown_as_a_problem_and_not_as_a_redirect()
    {
        using var context = CreateContext(new StubGateway().OnGet(TrialPath, Status(HttpStatusCode.Forbidden)), "/admin/accounts");

        var page = context.Render<Accounts>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Forbidden"));
        page.FindAll("tr[data-testid='trial-row']").ShouldBeEmpty();
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Admin_accounts_with_an_ended_session_show_a_login_link_and_do_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/admin/accounts", tokens: new FakeTokenProvider(_ => null));

        var page = context.Render<Accounts>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fadmin%2Faccounts");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }
}
