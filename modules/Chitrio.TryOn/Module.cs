global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
using Chitrio.TryOn.Settings;
using Smartstore.Engine.Modularity;
using Smartstore.Http;

namespace Chitrio.TryOn;

/// <summary>
/// Thin store-side module for two shopper buttons on the product page: "Mujh par try karein" (clothes) and
/// "Apni jagah mein dekhein" (furniture, decor, large items). No AI runs here: the photos go to the shop's Chitrio account.
/// Ships switched OFF.
/// </summary>
internal class Module : ModuleBase, IConfigurable
{
    public RouteInfo GetConfigurationRoute() => new("Configure", "LookAdmin", new { area = "Admin" });

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        await TrySaveSettingsAsync<TryOnSettings>();
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<TryOnSettings>();
        await base.UninstallAsync();
    }
}
