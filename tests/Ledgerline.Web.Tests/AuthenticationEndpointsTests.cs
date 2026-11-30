using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Ledgerline.Web.Tests;

public class AuthenticationEndpointsTests
{
    private const string Session = "sid-1";
    private static readonly UserTokens Tokens = new("access-1", "refresh-1", DateTimeOffset.UnixEpoch.AddHours(1));

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    [InlineData("/accounts?page=2", "/accounts?page=2")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("/\t/evil.example", "/")]
    [InlineData("http://evil.example/", "/")]
    [InlineData("accounts", "/")]
    public void Login_return_url_must_be_local(string? returnUrl, string expected) =>
        AuthenticationEndpoints.LocalUrlOrRoot(returnUrl).ShouldBe(expected);

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("", false)]
    public void Logout_without_a_session_goes_home_without_an_antiforgery_check(string? sessionId, bool antiforgeryValid)
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, Tokens);

        var result = AuthenticationEndpoints.Logout(sessionId, antiforgeryValid, store);

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/");
        store.TryGet(Session, out _).ShouldBeTrue();
    }

    [Fact]
    public void Logout_of_a_signed_in_user_with_an_invalid_antiforgery_token_is_refused()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, Tokens);

        var result = AuthenticationEndpoints.Logout(Session, antiforgeryValid: false, store);

        result.ShouldBeOfType<ProblemHttpResult>().StatusCode.ShouldBe(400);
        store.TryGet(Session, out _).ShouldBeTrue();
    }

    [Fact]
    public void Logout_of_a_signed_in_user_with_a_valid_antiforgery_token_ends_the_session_and_signs_out()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, Tokens);

        var result = AuthenticationEndpoints.Logout(Session, antiforgeryValid: true, store);

        var signOut = result.ShouldBeOfType<SignOutHttpResult>();
        signOut.AuthenticationSchemes.ShouldBe([CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
        signOut.Properties!.RedirectUri.ShouldBe("/");
        store.TryGet(Session, out _).ShouldBeFalse();
        store.TrySeed(Session, Tokens).ShouldBeFalse();
    }
}
