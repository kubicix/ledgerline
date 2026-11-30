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
}
