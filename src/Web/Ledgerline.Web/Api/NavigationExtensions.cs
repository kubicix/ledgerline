using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Components;

namespace Ledgerline.Web.Api;

public static class NavigationExtensions
{
    /// <summary>The login endpoint with the current page as the local return URL (<c>authentication/login?returnUrl=%2Fwallets</c>).</summary>
    public static string LoginUrl(this NavigationManager navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var returnUrl = "/" + navigation.ToBaseRelativePath(navigation.Uri);
        return AuthenticationEndpoints.LoginPath + "?returnUrl=" + Uri.EscapeDataString(returnUrl);
    }

    /// <summary>
    /// Sends the browser to the login endpoint with a full page load and the current page as the local return URL.
    /// A page calls it when the API reports <see cref="SessionExpiredException"/> (no usable token); there is no retry loop.
    /// </summary>
    public static void RedirectToLogin(this NavigationManager navigation) => navigation.NavigateTo(navigation.LoginUrl(), forceLoad: true);
}
