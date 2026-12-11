using Autofac;
using Chitrio.ReviewCard.Components;
using Chitrio.ReviewCard.Services;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Core.Widgets;
using Smartstore.Engine;
using Smartstore.Engine.Builders;

namespace Chitrio.ReviewCard;

internal class Startup : StarterBase
{
    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddScoped<CardBuilder>();
    }

    public override void ConfigureContainer(ContainerBuilder builder, IApplicationContext appContext)
    {
        if (appContext.IsInstalled)
        {
            builder.RegisterType<ReviewCardWidgetSource>().As<IWidgetSource>().InstancePerLifetimeScope();
        }
    }
}
