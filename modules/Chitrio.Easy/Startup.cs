using Autofac;
using Chitrio.Easy.Filters;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Engine;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Engine.Builders;
using Smartstore.Web.Controllers;

namespace Chitrio.Easy;

internal class Startup : StarterBase
{
    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddScoped<Services.CatalogService>();
        services.AddScoped<Services.CatalogImport>();
        services.AddScoped<Services.SeasonLimitService>();
        services.AddScoped<Services.ChPack>();   // was never registered: EasyCountry.Gate() threw on every Easy page (intl)
        services.Configure<MvcOptions>(o =>
        {
            o.Filters.AddEndpointFilter<EasyEntryFilter, PublicController>().WhenNonAjaxGet();
            o.Filters.AddEndpointFilter<EasyEntryFilter, Smartstore.Admin.Controllers.HomeController>().WhenNonAjaxGet();
        });
    }

    public override void ConfigureContainer(ContainerBuilder builder, IApplicationContext appContext)
    {
        // Season limit per Kisan ID (off unless a store switches it on): wraps the core cart validator.
        builder.RegisterDecorator<Services.SeasonLimitCartValidator, IShoppingCartValidator>();
    }
}
