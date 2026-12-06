using Chitrio.Login.Filters;
using Chitrio.Login.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Data;
using Smartstore.Data;
using Smartstore.Data.Providers;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Engine;
using Smartstore.Engine.Builders;

namespace Chitrio.Login;

internal class Startup : StarterBase
{
    public override bool Matches(IApplicationContext appContext) => appContext.IsInstalled;

    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        // Registers this assembly with the shop database so its migration (ChitrioLoginJti table) runs at startup.
        services.AddTransient<IDbContextConfigurationSource<SmartDbContext>, SmartDbContextConfigurer>();
        services.AddHttpClient(BrokerStatus.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(3));
        services.AddSingleton<BrokerStatus>();
        services.AddScoped<JtiStore>();
        services.AddScoped<CustomerLinker>();
        services.AddScoped<OwnerAccount>();
        services.AddScoped<LoginButtonsFilter>();
        services.AddScoped<ChPack>();

        // Login, register and the one-page checkout (another module's controller, so matched by route values, GET only).
        services.Configure<MvcOptions>(o => o.Filters.AddService<LoginButtonsFilter>());
    }

    class SmartDbContextConfigurer : IDbContextConfigurationSource<SmartDbContext>
    {
        public void Configure(IServiceProvider services, DbContextOptionsBuilder builder)
            => builder.UseDbFactory(b => b.AddModelAssembly(GetType().Assembly));
    }
}
