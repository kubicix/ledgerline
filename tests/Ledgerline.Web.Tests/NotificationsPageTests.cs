using System.Net;
using Bunit;
using Ledgerline.Web.Components.Pages;
using static Ledgerline.Web.Tests.PageTestSupport;
using static Ledgerline.Web.Tests.StubGateway;

namespace Ledgerline.Web.Tests;

public class NotificationsPageTests
{
    private const string Path = "/api/notifications";

    private static string Id(int n) => $"0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e{n:x2}";

    [Fact]
    public void Notifications_are_listed_in_the_order_the_api_returns_them_and_load_more_follows_the_cursor()
    {
        // The older notification comes first on purpose: the page does not sort.
        var gateway = new StubGateway()
            .OnGet(Path, Json(HttpStatusCode.OK, PageJson("n+1=",
                NotificationJson(Id(1), "payment-completed", "Sent", "Your top-up of 150.00 TRY is complete", "2026-11-10T10:00:00Z", "2026-11-10T10:00:01Z"),
                NotificationJson(Id(2), "payment-failed", "Failed", "Your payment failed", "2026-11-13T10:00:00Z"))))
            .OnGet(Path + "?cursor=n%2B1%3D", Json(HttpStatusCode.OK, PageJson(null, NotificationJson(Id(3), "payment-completed", "Sent", "Older", "2026-11-01T10:00:00Z"))));
        using var context = CreateContext(gateway, "/notifications");
        var page = context.Render<Notifications>();
        page.WaitForAssertion(() => Ids(page).Length.ShouldBe(2));
        Ids(page).ShouldBe([Id(1), Id(2)]);

        page.Find("button[data-testid='load-more']").Click();

        page.WaitForAssertion(() => Ids(page).ShouldBe([Id(1), Id(2), Id(3)]));
        page.FindAll("button[data-testid='load-more']").ShouldBeEmpty();
        gateway.To(HttpMethod.Get, Path + "?cursor=n%2B1%3D").ShouldHaveSingleItem();
    }

    [Fact]
    public void A_notification_shows_what_the_api_returned_and_nothing_more()
    {
        var gateway = new StubGateway().OnGet(Path, Json(HttpStatusCode.OK, PageJson(null,
            NotificationJson(Id(1), "payment-completed", "Sent", "Your top-up of 150.00 TRY is complete", "2026-11-13T13:15:32+03:00", "2026-11-13T10:15:33Z"))));
        using var context = CreateContext(gateway, "/notifications");

        var page = context.Render<Notifications>();

        page.WaitForAssertion(() => page.Find("[data-testid='notification-subject']"));
        page.Find("[data-testid='notification-subject']").TextContent.ShouldBe("Your top-up of 150.00 TRY is complete");
        page.Find("[data-testid='notification-template']").TextContent.ShouldBe("payment-completed");
        page.Find("[data-testid='notification-status']").TextContent.ShouldBe("Sent");
        page.Find("[data-testid='notification-created']").TextContent.ShouldBe("2026-11-13 10:15:32 UTC");
        page.Find("[data-testid='notification-sent']").TextContent.ShouldBe("2026-11-13 10:15:33 UTC");
        page.Find("a[data-testid='notification-payment']").GetAttribute("href").ShouldBe("payments/0193a7f2-5a00-7000-8000-000000000001");
        page.Find("table").QuerySelectorAll("th").Length.ShouldBe(6);
    }

    [Fact]
    public void A_notification_that_was_not_sent_and_has_no_payment_shows_blanks_not_links()
    {
        var gateway = new StubGateway().OnGet(Path, Json(HttpStatusCode.OK, PageJson(null,
            NotificationJson(Id(1), "reconciliation-mismatch", "Pending", "Mismatches found", paymentId: null))));
        using var context = CreateContext(gateway, "/notifications");

        var page = context.Render<Notifications>();

        page.WaitForAssertion(() => page.Find("[data-testid='notification-subject']"));
        page.Find("[data-testid='notification-sent']").TextContent.ShouldBeEmpty();
        page.FindAll("a[data-testid='notification-payment']").ShouldBeEmpty();
    }

    [Fact]
    public void No_notifications_says_so()
    {
        using var context = CreateContext(new StubGateway().OnGet(Path, Json(HttpStatusCode.OK, PageJson(null))), "/notifications");

        var page = context.Render<Notifications>();

        page.WaitForAssertion(() => page.Find("[data-testid='no-notifications']"));
    }

    [Fact]
    public void A_problem_from_the_api_is_shown()
    {
        var gateway = new StubGateway().OnGet(Path, Status(HttpStatusCode.ServiceUnavailable));
        using var context = CreateContext(gateway, "/notifications");

        var page = context.Render<Notifications>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem']"));
        page.FindAll("[data-testid='notification-subject']").ShouldBeEmpty();
        Redirects(context).ShouldBeEmpty();
    }

    [Fact]
    public void Notifications_with_an_ended_session_show_a_login_link_and_do_not_navigate()
    {
        var gateway = new StubGateway();
        using var context = CreateContext(gateway, "/notifications", tokens: new FakeTokenProvider(_ => null));

        var page = context.Render<Notifications>();

        page.WaitForAssertion(() => page.Find("[data-testid='problem-title']").TextContent.ShouldBe("Your session has ended"));
        page.Find("[data-testid='problem-login']").GetAttribute("href").ShouldBe("authentication/login?returnUrl=%2Fnotifications");
        Redirects(context).ShouldBeEmpty();
        gateway.Requests.ShouldBeEmpty();
    }

    private static string[] Ids(IRenderedComponent<Notifications> page) =>
        [.. page.FindAll("tr[data-testid='notification']").Select(row => row.GetAttribute("data-notification-id")!)];
}
