global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
using Chitrio.Checkout.Settings;
using Smartstore.Engine.Modularity;

namespace Chitrio.Checkout;

internal class Module : ModuleBase
{
    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        await TrySaveSettingsAsync<ChitrioCheckoutSettings>();
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<ChitrioCheckoutSettings>();
        await base.UninstallAsync();
    }
}
