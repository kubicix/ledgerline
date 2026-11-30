using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using Ledgerline.Web.Api;
using Ledgerline.Web.Auth;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Ledgerline.Web.Tests;

/// <summary>Shared setup of the page tests: the real client pipeline over a stub gateway, a signed-in user, a manual clock.</summary>
internal static class PageTestSupport
{
    /// <summary>
    /// A bunit context with the user signed in (session id <paramref name="sessionId"/>), the typed client wired to
    /// <paramref name="gateway"/>, and the browser on <paramref name="path"/>. When <paramref name="time"/> is given, the
    /// payment poller uses it instead of the real clock (injected into the poller only, so bunit's own waits stay real).
    /// </summary>
    public static BunitContext CreateContext(StubGateway gateway, string path = "/wallets", FakeTokenProvider? tokens = null,
        string? sessionId = "sid-1", string[]? roles = null, ManualTimeProvider? time = null)
    {
        var context = new BunitContext();
        var authorization = context.AddAuthorization();
        authorization.SetAuthorized("alice");
        if (roles is not null) authorization.SetRoles(roles);
        if (sessionId is not null) authorization.SetClaims(new Claim(AuthClaims.SessionId, sessionId));
        context.Services.AddSingleton<IUserTokenProvider>(tokens ?? new FakeTokenProvider(session => "access-of-" + session));
        context.Services.AddLedgerlineApi(new Uri("http://gateway.test")).ConfigurePrimaryHttpMessageHandler(() => gateway);
        if (time is not null) context.Services.AddTransient(services => new PaymentPoller(services.GetRequiredService<LedgerlineApi>(), time));
        context.Services.GetRequiredService<NavigationManager>().NavigateTo(path);
        return context;
    }

    /// <summary>The navigations the page started: newest first, without the first one that put the browser on the page.</summary>
    public static NavigationHistory[] Redirects(BunitContext context) =>
        ((BunitNavigationManager)context.Services.GetRequiredService<NavigationManager>()).History.SkipLast(1).ToArray();
}
