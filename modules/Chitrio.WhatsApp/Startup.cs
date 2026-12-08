using Chitrio.WhatsApp.Filters;
using Chitrio.WhatsApp.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Engine;
using Smartstore.Engine.Builders;

namespace Chitrio.WhatsApp;

internal class Startup : StarterBase
{
    // Do not hook into the install wizard: the filters need the database (fresh install returned 500).
    public override bool Matches(IApplicationContext appContext) => appContext.IsInstalled;

    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddHttpClient(ChitrioWaClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<ChitrioWaClient>();
        services.AddScoped<WaCatalogService>();
        services.AddScoped<WaEventService>();
        services.AddScoped<ChPack>();

        // The "WhatsApp par order updates" box on the checkout pages.
        services.Configure<MvcOptions>(o => o.Filters.Add<CheckoutOptInFilter>());
    }
}
