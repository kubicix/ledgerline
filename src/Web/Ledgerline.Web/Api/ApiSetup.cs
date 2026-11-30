using Ledgerline.Web.Auth;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ledgerline.Web.Api;

public static class ApiSetup
{
    /// <summary>
    /// Registers <see cref="LedgerlineApi"/> as a typed client of the gateway at <paramref name="gatewayBaseAddress"/>
    /// (configuration key <c>Gateway:BaseUrl</c>), with <see cref="AccessTokenHandler"/> adding the bearer token.
    /// Also registers <see cref="PaymentPoller"/> (on the system clock unless a <see cref="TimeProvider"/> is registered).
    /// Needs <see cref="IUserTokenProvider"/> and an <c>AuthenticationStateProvider</c> to be registered.
    /// </summary>
    public static IHttpClientBuilder AddLedgerlineApi(this IServiceCollection services, Uri gatewayBaseAddress)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(gatewayBaseAddress);
        services.AddTransient<AccessTokenHandler>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddTransient<PaymentPoller>();
        return services.AddHttpClient<LedgerlineApi>(client =>
            {
                client.BaseAddress = gatewayBaseAddress;
                client.Timeout = TimeSpan.FromSeconds(30);
            })
            .AddHttpMessageHandler<AccessTokenHandler>();
    }
}
