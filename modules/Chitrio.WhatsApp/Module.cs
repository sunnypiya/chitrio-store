global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
using Chitrio.WhatsApp.Services;
using Chitrio.WhatsApp.Settings;
using Chitrio.WhatsApp.Tasks;
using Smartstore.Engine.Modularity;
using Smartstore.Http;
using Smartstore.Scheduling;

namespace Chitrio.WhatsApp;

/// <summary>
/// Thin store-side reporter for Chitrio's WhatsApp service: new orders, order updates and carts left behind go to the
/// shop's Chitrio account over HTTPS; Chitrio decides and sends the WhatsApp messages. No WhatsApp credentials live here.
/// </summary>
internal class Module : ModuleBase, IConfigurable
{
    private readonly ITaskStore _taskStore;

    public Module(ITaskStore taskStore)
    {
        _taskStore = taskStore;
    }

    public RouteInfo GetConfigurationRoute() => new("Configure", "ChitrioWaAdmin", new { area = "Admin" });

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        await TrySaveSettingsAsync(new ChitrioWaSettings { LinkSecret = WaLinks.NewSecret() });
        await _taskStore.GetOrAddTaskAsync<ChitrioWaTask>(x =>
        {
            x.Name = "Chitrio WhatsApp: order alerts and cart reminders";
            x.CronExpression = "* * * * *";
            x.Enabled = true;
        });
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await _taskStore.TryDeleteTaskAsync<ChitrioWaTask>();
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<ChitrioWaSettings>();
        await base.UninstallAsync();
    }
}
