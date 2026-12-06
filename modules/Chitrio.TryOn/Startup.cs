using Autofac;
using Chitrio.TryOn.Components;
using Chitrio.TryOn.Filters;
using Chitrio.TryOn.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Admin.Controllers;
using Smartstore.Core.Widgets;
using Smartstore.Engine;
using Smartstore.Engine.Builders;

namespace Chitrio.TryOn;

internal class Startup : StarterBase
{
    // Do not hook into the install wizard: the widget and filter need the database.
    public override bool Matches(IApplicationContext appContext) => appContext.IsInstalled;

    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        // Chitrio answers a start in seconds (the picture itself is made in the background and polled).
        services.AddHttpClient(LookClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60))
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<LookClient>();
        services.AddScoped<LookProducts>();
        services.AddScoped<Services.ChPack>();
        services.Configure<MvcOptions>(o =>
        {
            o.Filters.AddEndpointFilter<ProductLookAdminFilter, ProductController>().WhenNonAjaxGet();
        });
    }

    public override void ConfigureContainer(ContainerBuilder builder, IApplicationContext appContext)
    {
        if (appContext.IsInstalled)
            builder.RegisterType<LookWidgetSource>().As<IWidgetSource>().InstancePerLifetimeScope();
    }
}
