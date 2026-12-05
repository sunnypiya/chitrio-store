global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
using Chitrio.AI.Settings;
using Smartstore.Engine.Modularity;
using Smartstore.Http;
using Smartstore.Scheduling;

namespace Chitrio.AI;

/// <summary>
/// Thin store-side client for Chitrio's private AI service (photo to product listing, product video).
/// No AI runs here: the module only forwards the photo / product to the shop's Chitrio account over HTTPS.
/// </summary>
internal class Module : ModuleBase, IConfigurable
{
    private readonly Smartstore.Scheduling.ITaskStore _taskStore;

    public Module(Smartstore.Scheduling.ITaskStore taskStore)
    {
        _taskStore = taskStore;
    }

    /// <summary>The attach + monthly pack task. Also called on every start so stores that installed the module before
    /// the task existed get it (InstallAsync does not run again for them).</summary>
    internal static Task EnsureTaskAsync(Smartstore.Scheduling.ITaskStore store) =>
        store.GetOrAddTaskAsync<Tasks.ChitrioAiVideoTask>(x =>
        {
            x.Name = "Chitrio AI: attach product videos, monthly video pack";
            x.CronExpression = "*/10 * * * *";
            x.Enabled = true;
        });

    public RouteInfo GetConfigurationRoute() => new("Configure", "ChitrioAi", new { area = "Admin" });

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        await TrySaveSettingsAsync<ChitrioAiSettings>();
        await EnsureTaskAsync(_taskStore);
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<ChitrioAiSettings>();
        await _taskStore.TryDeleteTaskAsync<Tasks.ChitrioAiVideoTask>();
        await base.UninstallAsync();
    }
}
