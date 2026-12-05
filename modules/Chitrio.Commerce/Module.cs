global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
global using Smartstore.Core.Checkout.Orders;
global using Smartstore.Core.Common;
global using Smartstore.Core.Widgets;
using Chitrio.Commerce.Settings;
using Smartstore.Core.Common.Configuration;
using Smartstore.Core.Configuration;
using Smartstore.Core.Stores;
using Smartstore.Engine.Modularity;
using Smartstore.Http;
using Smartstore.Scheduling;

namespace Chitrio.Commerce;

internal class Module : ModuleBase, IConfigurable
{
    private readonly ISettingFactory _settingFactory;
    private readonly IStoreContext _storeContext;

    private readonly Smartstore.Scheduling.ITaskStore _taskStore;

    public Module(ISettingFactory settingFactory, IStoreContext storeContext, Smartstore.Scheduling.ITaskStore taskStore)
    {
        _taskStore = taskStore;
        _settingFactory = settingFactory;
        _storeContext = storeContext;
    }

    public RouteInfo GetConfigurationRoute() => new("Configure", "CommerceAdmin", new { area = "Admin" });

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();

        // Sensible India defaults, pre-filled from the shop's company details.
        var company = await _settingFactory.LoadSettingsAsync<CompanyInformationSettings>();
        var s = new CommerceSettings
        {
            UpiPayeeName = company.CompanyName.NullEmpty() ?? _storeContext.CurrentStore?.Name,
            LegalName = company.CompanyName,
            Gstin = Core.Gstin.IsValid(company.VatId) ? Core.Gstin.Normalize(company.VatId) : null,
            GstRegistered = Core.Gstin.IsValid(company.VatId),
            ShiprocketWebhookToken = Guid.NewGuid().ToString("N")
        };
        await TrySaveSettingsAsync(s);
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await _taskStore.TryDeleteTaskAsync<Tasks.CodShieldTask>();
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<CommerceSettings>();
        await base.UninstallAsync();
    }
}
