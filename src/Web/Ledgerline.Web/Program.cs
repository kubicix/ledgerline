using Ledgerline.BuildingBlocks.Web.Health;
using Ledgerline.BuildingBlocks.Web.Telemetry;
using Ledgerline.Web.Auth;
using Ledgerline.Web.Components;

var builder = WebApplication.CreateBuilder(args);
builder.AddLedgerlineTelemetry("web");
builder.AddLedgerlineWebAuthentication();
builder.Services.AddHealthChecks();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapLedgerlineHealthEndpoints();
app.MapLedgerlineAuthenticationEndpoints();
app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

namespace Ledgerline.Web
{
    /// <summary>Anchor type for architecture tests.</summary>
    public partial class Program;
}
