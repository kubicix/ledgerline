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
