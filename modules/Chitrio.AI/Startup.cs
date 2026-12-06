using Chitrio.AI.Filters;
using Chitrio.AI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Admin.Controllers;
using Smartstore.Engine;
using Smartstore.Engine.Builders;

namespace Chitrio.AI;

internal class Startup : StarterBase
{
    // Do not hook into the install wizard: the filters need the database (fresh install returned 500).
    public override bool Matches(IApplicationContext appContext) => appContext.IsInstalled;

    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        // Video renders and photo reads can take a while on the Chitrio side; the download of a finished video too.
        services.AddHttpClient(ChitrioAiClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(120))
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<ChitrioAiClient>();
        services.AddScoped<ChitrioVideoService>();
        services.AddScoped<Services.ChPack>();

        // Buttons on the admin product list, create and edit pages.
        services.Configure<MvcOptions>(o =>
        {
            o.Filters.AddEndpointFilter<ProductAdminFilter, ProductController>().WhenNonAjaxGet();
        });
    }
}
