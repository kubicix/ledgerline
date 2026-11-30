using System.Text;
using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Authentication;

namespace Ledgerline.Web.Tests;

public class SessionTokensTests
{
    [Fact]
    public void Realm_roles_are_read_from_the_access_token()
    {
        var accessToken = Part("""{"alg":"RS256","typ":"JWT"}""") + "." + Part("""{"sub":"u1","roles":["customer","admin"]}""") + ".c2ln";

        SessionTokens.RolesOf(accessToken).ShouldBe(["customer", "admin"], ignoreOrder: true);
    }

    [Fact]
    public void Saved_tokens_are_read_from_the_cookie_properties()
    {
        var properties = new AuthenticationProperties();
        properties.StoreTokens([
            new AuthenticationToken { Name = "access_token", Value = "access-1" },
            new AuthenticationToken { Name = "refresh_token", Value = "refresh-1" },
            new AuthenticationToken { Name = "expires_at", Value = "2026-11-30T12:05:00.0000000+00:00" }
        ]);

        SessionTokens.FromProperties(properties).ShouldBe(
            new UserTokens("access-1", "refresh-1", new DateTimeOffset(2026, 11, 30, 12, 5, 0, TimeSpan.Zero)));
        SessionTokens.FromProperties(new AuthenticationProperties()).ShouldBeNull();
    }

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

    private static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
