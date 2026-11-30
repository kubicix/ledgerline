using Bunit;
using Ledgerline.Web.Components.Layout;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Ledgerline.Web.Tests;

public class MainLayoutTests
{
    [Fact]
    public void A_signed_in_user_sees_the_Pay_link_and_no_merchant_link()
    {
        using var context = Context(roles: ["customer"]);

        var layout = Render(context);

        layout.Find("a[href='pay']").TextContent.ShouldBe("Pay");
        layout.FindAll("a[href='merchant/payments']").ShouldBeEmpty();
    }

    [Fact]
    public void A_merchant_also_sees_the_Merchant_payments_link()
    {
        using var context = Context(roles: ["merchant"]);

        var layout = Render(context);

        layout.Find("a[href='pay']");
        layout.Find("a[href='merchant/payments']").TextContent.ShouldBe("Merchant payments");
    }

    [Fact]
    public void An_anonymous_visitor_sees_neither_link()
    {
        using var context = new BunitContext();
        context.AddAuthorization();
        AddAntiforgery(context);

        var layout = Render(context);

        layout.FindAll("a[href='pay']").ShouldBeEmpty();
        layout.FindAll("a[href='merchant/payments']").ShouldBeEmpty();
    }

    [Fact]
    public void Admin_menu_is_hidden_for_customer()
    {
        using var context = Context(roles: ["customer"]);

        var layout = Render(context);

        layout.FindAll("[data-testid='admin-menu']").ShouldBeEmpty();
        layout.FindAll("a[href^='admin/']").ShouldBeEmpty();
        // A merchant is no admin either.
        using var merchant = Context(roles: ["customer", "merchant"]);
        var merchantLayout = Render(merchant);
        merchantLayout.FindAll("[data-testid='admin-menu']").ShouldBeEmpty();
        merchantLayout.FindAll("a[href^='admin/']").ShouldBeEmpty();
        // The same layout does show the links to an admin, so the absence above is the role at work.
        using var admin = Context(roles: ["admin"]);
        Render(admin).FindAll("a[href^='admin/']").Select(link => link.GetAttribute("href")).ShouldBe(["admin/risk-rules", "admin/reconciliation", "admin/accounts"]);
    }

    [Fact]
    public void Admin_menu_lists_the_three_admin_pages_for_an_admin()
    {
        using var context = Context(roles: ["admin"]);

        var layout = Render(context);

        var menu = layout.Find("[data-testid='admin-menu']");
        menu.QuerySelectorAll("a").Select(link => link.GetAttribute("href")).ShouldBe(["admin/risk-rules", "admin/reconciliation", "admin/accounts"]);
        menu.QuerySelectorAll("a").Select(link => link.TextContent).ShouldBe(["Risk rules", "Reconciliation", "Accounts"]);
    }

    [Fact]
    public void A_signed_in_user_sees_the_Statement_and_Notifications_links_and_an_anonymous_visitor_does_not()
    {
        using var context = Context(roles: ["customer"]);
        var layout = Render(context);
        layout.Find("a[href='statement']").TextContent.ShouldBe("Statement");
        layout.Find("a[href='notifications']").TextContent.ShouldBe("Notifications");

        using var anonymous = new BunitContext();
        anonymous.AddAuthorization();
        AddAntiforgery(anonymous);
        var anonymousLayout = Render(anonymous);
        anonymousLayout.FindAll("a[href='statement']").ShouldBeEmpty();
        anonymousLayout.FindAll("a[href='notifications']").ShouldBeEmpty();
        anonymousLayout.FindAll("[data-testid='admin-menu']").ShouldBeEmpty();
    }

    private static BunitContext Context(string[] roles)
    {
        var context = new BunitContext();
        var authorization = context.AddAuthorization();
        authorization.SetAuthorized("alice");
        authorization.SetRoles(roles);
        AddAntiforgery(context);
        return context;
    }

    private static void AddAntiforgery(BunitContext context) =>
        context.Services.AddSingleton<Microsoft.AspNetCore.Components.Forms.AntiforgeryStateProvider, NoAntiforgery>();

    private static IRenderedComponent<MainLayout> Render(BunitContext context) =>
        context.Render<MainLayout>(parameters => parameters.Add(layout => layout.Body, (RenderFragment)(_ => { })));

    private sealed class NoAntiforgery : Microsoft.AspNetCore.Components.Forms.AntiforgeryStateProvider
    {
        public override Microsoft.AspNetCore.Components.Forms.AntiforgeryRequestToken? GetAntiforgeryToken() => null;
    }
}
