using Bunit;
using Ledgerline.Web.Components.Pages;

namespace Ledgerline.Web.Tests;

public class HomeTests
{
    [Fact]
    public void Home_shows_login_link_when_anonymous()
    {
        using var context = new BunitContext();
        context.AddAuthorization();

        var home = context.Render<Home>();

        home.Find("a[href^='authentication/login']").TextContent.ShouldContain("Log in");
        home.Markup.ShouldNotContain("Signed in as");
    }

    [Fact]
    public void Home_shows_user_name_and_roles_when_authenticated()
    {
        using var context = new BunitContext();
        var authorization = context.AddAuthorization();
        authorization.SetAuthorized("alice");
        authorization.SetRoles("customer", "admin");

        var home = context.Render<Home>();

        home.Find("[data-testid='user-name']").TextContent.ShouldBe("alice");
        home.FindAll("[data-testid='user-role']").Select(role => role.TextContent).ShouldBe(["admin", "customer"], ignoreOrder: true);
        home.FindAll("a[href^='authentication/login']").ShouldBeEmpty();
    }
}
