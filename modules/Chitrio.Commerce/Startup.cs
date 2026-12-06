using Autofac;
using Chitrio.Commerce.Components;
using Chitrio.Commerce.Services;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Engine;
using Smartstore.Engine.Builders;

namespace Chitrio.Commerce;

internal class Startup : StarterBase
{
    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddHttpClient(DeliveryService.HttpClientName, c =>
        {
            c.BaseAddress = new Uri(Core.ShiprocketApi.BaseUrl);
            c.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddScoped<DeliveryService>();
        services.AddScoped<GstInvoiceService>();
        services.AddScoped<CourierService>();
        services.AddScoped<CodShieldService>();
        services.AddScoped<ChPack>();
    }

    public override void ConfigureContainer(ContainerBuilder builder, IApplicationContext appContext)
    {
        if (appContext.IsInstalled)
        {
            builder.RegisterType<CommerceWidgetSource>().As<IWidgetSource>().InstancePerLifetimeScope();
        }
    }
}
