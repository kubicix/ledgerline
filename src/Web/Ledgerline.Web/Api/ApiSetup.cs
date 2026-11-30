using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Components;

namespace Ledgerline.Web.Api;

public static class ApiSetup
{
    /// <summary>
    /// Registers <see cref="LedgerlineApi"/> as a typed client of the gateway at <paramref name="gatewayBaseAddress"/>
    /// (configuration key <c>Gateway:BaseUrl</c>), with <see cref="AccessTokenHandler"/> adding the bearer token.
    /// Needs <see cref="IUserTokenProvider"/> and an <c>AuthenticationStateProvider</c> to be registered.
    /// </summary>
    public static IHttpClientBuilder AddLedgerlineApi(this IServiceCollection services, Uri gatewayBaseAddress)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(gatewayBaseAddress);
        services.AddTransient<AccessTokenHandler>();
        return services.AddHttpClient<LedgerlineApi>(client =>
            {
                client.BaseAddress = gatewayBaseAddress;
                client.Timeout = TimeSpan.FromSeconds(30);
            })
            .AddHttpMessageHandler<AccessTokenHandler>();
    }

    /// <summary>
    /// Sends the browser to the login endpoint with a full page load and the current page as the local return URL.
    /// A page calls it when the API reports <see cref="SessionExpiredException"/>; there is no retry loop.
    /// </summary>
    public static void RedirectToLogin(this NavigationManager navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var returnUrl = "/" + navigation.ToBaseRelativePath(navigation.Uri);
        navigation.NavigateTo(AuthenticationEndpoints.LoginPath + "?returnUrl=" + Uri.EscapeDataString(returnUrl), forceLoad: true);
    }
}
