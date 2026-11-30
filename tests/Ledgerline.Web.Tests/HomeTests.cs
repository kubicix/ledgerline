using System.Security.Claims;
using Bunit;
using Ledgerline.Web.Auth;
using Ledgerline.Web.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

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

    [Fact]
    public void Home_shows_roles_of_a_keycloak_sign_in()
    {
        // The identity the OIDC handler builds: name and role claim types from AuthenticationSetup, roles from the access token.
        var accessToken = SessionTokensTests.Part("""{"alg":"RS256","typ":"JWT"}""") + "." +
            SessionTokensTests.Part("""{"sub":"u1","roles":["customer","admin"]}""") + ".c2ln";
        var identity = new ClaimsIdentity([new Claim(AuthClaims.Name, "alice"), new Claim(AuthClaims.SessionId, "s1")],
            "AuthenticationTypes.Federation", AuthClaims.Name, AuthClaims.Roles);
        identity.AddClaims(SessionTokens.RolesOf(accessToken).Select(role => new Claim(AuthClaims.Roles, role)));
        var user = new ClaimsPrincipal(identity);
        using var context = new BunitContext();
        context.AddAuthorization().SetAuthorized("alice");

        var home = context.Render(builder =>
        {
            builder.OpenComponent<CascadingValue<Task<AuthenticationState>>>(0);
            builder.AddAttribute(1, "Value", Task.FromResult(new AuthenticationState(user)));
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(child =>
            {
                child.OpenComponent<Home>(0);
                child.CloseComponent();
            }));
            builder.CloseComponent();
        });

        user.IsInRole("admin").ShouldBeTrue();
        user.IsInRole("customer").ShouldBeTrue();
        home.Find("[data-testid='user-name']").TextContent.ShouldBe("alice");
        home.FindAll("[data-testid='user-role']").Select(role => role.TextContent).ShouldBe(["admin", "customer"]);
    }
}
