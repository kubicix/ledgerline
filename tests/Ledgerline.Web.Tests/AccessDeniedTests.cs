using Bunit;
using Ledgerline.Web.Auth;
using Ledgerline.Web.Components.Pages;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ledgerline.Web.Tests;

public class AccessDeniedTests
{
    [Fact]
    public void The_page_says_a_role_is_missing_without_claiming_the_visitor_is_signed_in_and_links_home()
    {
        using var context = new BunitContext();
        context.AddAuthorization().SetAuthorized("alice");

        var page = context.Render<AccessDenied>();

        page.Find("[data-testid='access-denied']").TextContent.ShouldContain("role");
        page.Find("[data-testid='access-denied']").TextContent.ShouldNotContain("signed in");
        page.Find("a[data-testid='access-denied-home']").GetAttribute("href").ShouldBe("");
    }

    [Fact]
    public void The_page_does_not_show_the_return_url_it_was_redirected_with()
    {
        using var context = new BunitContext();
        context.AddAuthorization().SetAuthorized("alice");
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/access-denied?ReturnUrl=%2Fadmin%2Frisk-rules");

        var page = context.Render<AccessDenied>();

        page.Markup.ShouldNotContain("risk-rules");
        page.Markup.ShouldNotContain("ReturnUrl");
    }

    [Fact]
    public void Cookie_authentication_sends_a_forbidden_user_to_the_page()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Auth:Authority"] = "http://localhost:8081/realms/test";
        builder.Configuration["Auth:ClientId"] = "test";
        builder.AddLedgerlineWebAuthentication();
        using var services = builder.Services.BuildServiceProvider();

        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);

        cookie.AccessDeniedPath.Value.ShouldBe("/access-denied");
    }
}
