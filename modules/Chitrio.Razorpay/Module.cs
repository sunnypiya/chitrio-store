global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
global using Smartstore.Core.Checkout.Orders;
global using Smartstore.Core.Common;
global using Smartstore.Core.Widgets;
using Chitrio.Razorpay.Settings;
using Smartstore.Engine.Modularity;
using Smartstore.Http;

namespace Chitrio.Razorpay;

internal class Module : ModuleBase, IConfigurable
{
    public RouteInfo GetConfigurationRoute() => new("Configure", "RazorpayAdmin", new { area = "Admin" });

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        await TrySaveSettingsAsync<RazorpaySettings>();
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<RazorpaySettings>();
        await base.UninstallAsync();
    }
}
