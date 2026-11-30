using Ledgerline.Web.Auth;

namespace Ledgerline.Web.Tests;

public class AuthenticationEndpointsTests
{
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
}
