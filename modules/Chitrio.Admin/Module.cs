global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
using Chitrio.Admin.Services;
using Chitrio.Admin.Settings;
using Smartstore.Engine.Modularity;

namespace Chitrio.Admin;

/// <summary>
/// Chitrio look for the shop admin. Additive only: CSS/JS layer, menu trim through MenuBuiltEvent, dashboard default layout
/// through DashboardLayoutBuiltEvent, admin wording (English plain words + Hindi) written to LocaleStringResource.
/// Uninstall = stock Smartstore admin again (wording stays; it is only text).
/// </summary>
internal class Module : ModuleBase
{
    private readonly AdminTexts _texts;

    public Module(AdminTexts texts) => _texts = texts;

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        await TrySaveSettingsAsync<ChitrioAdminSettings>();
        await _texts.ApplyAsync(force: true);
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<ChitrioAdminSettings>();
        await base.UninstallAsync();
    }
}
