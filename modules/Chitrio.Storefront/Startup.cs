using Autofac;
using Chitrio.Storefront.Filters;
using Chitrio.Storefront.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Core;
using Smartstore.Engine;
using Smartstore.Engine.Builders;
using Smartstore.Web.Controllers;

namespace Chitrio.Storefront;

internal class Startup : StarterBase
{
    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddScoped<Services.ChPack>();
        services.Configure<MvcOptions>(o =>
        {
            o.Filters.AddEndpointFilter<PwaIncludeFilter, PublicController>().WhenNonAjax();
        });
    }

    public override void ConfigureContainer(ContainerBuilder builder, IApplicationContext appContext)
    {
        // One buyer = one guest session (no cart/language sharing between visitors on the same mobile IP).
        if (appContext.IsInstalled)
        {
            builder.RegisterType<ChitrioWorkContextSource>().As<IWorkContextSource>().InstancePerLifetimeScope();
        }
    }
}
