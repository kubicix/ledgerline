using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public class StatementPageTests
{
    private const string OtherWalletId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e91";
    private static readonly string EntriesPath = $"/api/accounts/{CustomerWalletId}/entries";

    private static string Entry(int n, string type = "Transfer", string direction = "Debit", long amountMinor = 2500, long balanceAfterMinor = 7500) =>
        EntryJson($"0193a7f3-0000-7000-8000-0000000000{n:x2}", type, direction, amountMinor, balanceAfterMinor);

    [Fact]
    public void Statement_paginates()
    {
        // Entries are not in time or balance order on purpose: the page shows them as the API returns them.
        // The cursor needs escaping, so a page that did not encode it would ask for a different route.
        var gateway = Gateway()
            .OnGet(EntriesPath, Json(HttpStatusCode.OK, PageJson("next+1=", Entry(3, "TopUp", "Credit", 1000, 1000), Entry(9), Entry(1, "Refund", "Credit", 50, 7550))))
            .OnGet(EntriesPath + "?cursor=next%2B1%3D", Json(HttpStatusCode.OK, PageJson(null, Entry(2, "Capture"), Entry(7))));
        using var context = CreateContext(gateway, "/statement");
        var page = context.Render<Statement>();
        page.WaitForAssertion(() => EntryIds(page).Length.ShouldBe(3));
        EntryIds(page).Select(id => id[^2..]).ShouldBe(["03", "09", "01"]);
        gateway.To(HttpMethod.Get, EntriesPath).ShouldHaveSingleItem();

        page.Find("button[data-testid='load-more']").Click();

        page.WaitForAssertion(() => EntryIds(page).Length.ShouldBe(5));
        EntryIds(page).Select(id => id[^2..]).ShouldBe(["03", "09", "01", "02", "07"]);
        // The second request carried the cursor of the first answer; there was no third request, and no next-page control is left.
        gateway.To(HttpMethod.Get, EntriesPath + "?cursor=next%2B1%3D").ShouldHaveSingleItem();
        gateway.Requests.Count(request => request.PathAndQuery.StartsWith(EntriesPath, StringComparison.Ordinal)).ShouldBe(2);
        page.FindAll("button[data-testid='load-more']").ShouldBeEmpty();
    }

    [Fact]
    public void A_statement_line_shows_amounts_in_major_units_and_time_in_utc()
    {
        var gateway = Gateway().OnGet(EntriesPath, Json(HttpStatusCode.OK,
            PageJson(null, EntryJson("0193a7f3-0000-7000-8000-00000000000a", "Transfer", "Debit", 2500, 7505, "2026-11-13T13:16:02+03:00"))));
        using var context = CreateContext(gateway, "/statement");

        var page = context.Render<Statement>();

        page.WaitForAssertion(() => page.Find("[data-testid='entry-amount']"));
        page.Find("[data-testid='entry-posted']").TextContent.ShouldBe("2026-11-13 10:16:02 UTC");
        page.Find("[data-testid='entry-type']").TextContent.ShouldBe("Transfer");
        page.Find("[data-testid='entry-direction']").TextContent.ShouldBe("Debit");
        page.Find("[data-testid='entry-amount']").TextContent.ShouldBe("25.00 TRY");
        page.Find("[data-testid='entry-balance']").TextContent.ShouldBe("75.05 TRY");
        page.Find("a[data-testid='entry-payment']").GetAttribute("href").ShouldBe("payments/0193a7f2-5a00-7000-8000-000000000001");
    }

    [Fact]
    public void Picking_another_wallet_starts_again_from_the_first_page()
    {
        var otherPath = $"/api/accounts/{OtherWalletId}/entries";
        var gateway = new StubGateway()
            .OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(CustomerWalletId, "TRY", 0) + "," + AccountJson(OtherWalletId, "EUR", 0) + "]"))
            .OnGet(EntriesPath, Json(HttpStatusCode.OK, PageJson("c1", Entry(1))))
            .OnGet(otherPath, Json(HttpStatusCode.OK, PageJson(null, Entry(5))));
        using var context = CreateContext(gateway, "/statement");
        var page = context.Render<Statement>();
        page.WaitForAssertion(() => EntryIds(page).Length.ShouldBe(1));
        page.FindAll("button[data-testid='load-more']").Count.ShouldBe(1);

        page.Find("select[name='wallet']").Change(OtherWalletId);

        page.WaitForAssertion(() => EntryIds(page).Select(id => id[^2..]).ShouldBe(["05"]));
        page.FindAll("button[data-testid='load-more']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, otherPath).ShouldHaveSingleItem();
    }

    [Fact]
    public void A_wallet_without_entries_says_so()
    {
        using var context = CreateContext(Gateway().OnGet(EntriesPath, Json(HttpStatusCode.OK, PageJson(null))), "/statement");

        var page = context.Render<Statement>();

        page.WaitForAssertion(() => page.Find("[data-testid='no-entries']"));
        page.FindAll("[data-testid='entry']").ShouldBeEmpty();
    }

    [Fact]
    public void A_caller_without_wallets_is_told_so_and_no_statement_is_requested()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", Json(HttpStatusCode.OK, "[]"));
        using var context = CreateContext(gateway, "/statement");

        var page = context.Render<Statement>();

        page.WaitForAssertion(() => page.Find("[data-testid='no-wallets']"));
        gateway.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public void A_problem_from_the_api_is_shown_and_the_page_does_not_redirect()
    {
        var gateway = Gateway().OnGet(EntriesPath, Problem(HttpStatusCode.NotFound,
            """{"type":"urn:ledgerline:problem:not-found","title":"Not found","status":404,"detail":"The account was not found."}"""));
        using var context = CreateContext(gateway, "/statement");

        var page = context.Render<Statement>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Not found"));
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Statement_with_an_ended_session_shows_a_login_link_and_does_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/statement", tokens: new FakeTokenProvider(_ => null));

        var page = context.Render<Statement>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fstatement");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    /// <summary>A gateway with one TRY customer wallet; the test scripts its entries.</summary>
    private static StubGateway Gateway() => new StubGateway()
        .OnGet("/api/accounts", Json(HttpStatusCode.OK, "[" + AccountJson(CustomerWalletId, "TRY", 0) + "]"));

    private static string[] EntryIds(IRenderedComponent<Statement> page) =>
        [.. page.FindAll("tr[data-testid='entry']").Select(row => row.GetAttribute("data-entry-id")!)];
}
