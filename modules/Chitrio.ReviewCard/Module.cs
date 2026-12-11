global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
using Chitrio.ReviewCard.Settings;
using Smartstore.Engine.Modularity;
using Smartstore.Http;

namespace Chitrio.ReviewCard;

internal class Module : ModuleBase, IConfigurable
{
    public RouteInfo GetConfigurationRoute() => new("Configure", "ReviewCardAdmin", new { area = "Admin" });

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        // Empty settings: the card wording is filled in for the shop's country when the page is opened the first time.
        await TrySaveSettingsAsync(new ReviewCardSettings());
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<ReviewCardSettings>();
        await base.UninstallAsync();
    }
}
