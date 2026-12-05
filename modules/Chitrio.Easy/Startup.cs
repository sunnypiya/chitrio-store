using Chitrio.Easy.Filters;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Engine;
using Smartstore.Engine.Builders;
using Smartstore.Web.Controllers;

namespace Chitrio.Easy;

internal class Startup : StarterBase
{
    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddScoped<Services.CatalogService>();
        services.AddScoped<Services.CatalogImport>();
        services.Configure<MvcOptions>(o =>
        {
            o.Filters.AddEndpointFilter<EasyEntryFilter, PublicController>().WhenNonAjaxGet();
            o.Filters.AddEndpointFilter<EasyEntryFilter, Smartstore.Admin.Controllers.HomeController>().WhenNonAjaxGet();
        });
    }
}
