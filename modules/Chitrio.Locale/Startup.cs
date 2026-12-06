using Chitrio.Locale.Services;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Engine;
using Smartstore.Engine.Builders;

namespace Chitrio.Locale;

internal class Startup : StarterBase
{
    public override void ConfigureServices(IServiceCollection services, IApplicationContext appContext)
    {
        services.AddScoped<RawTables>();
        services.AddScoped<PackApplier>();
    }
}
