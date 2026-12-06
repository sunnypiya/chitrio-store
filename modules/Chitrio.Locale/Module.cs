global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.Extensions.Logging;
global using Smartstore;
global using Smartstore.Core;
global using Smartstore.Core.Configuration;
global using Smartstore.Core.Data;
using Smartstore.Engine.Modularity;

namespace Chitrio.Locale;

/// <summary>
/// Country packs for Chitrio shops. Installing the module changes nothing: a pack is applied only by
/// POST /chitrio/locale/apply (see provision/box/apply_pack.sh). India is the built-in default and is never written.
/// </summary>
internal class Module : ModuleBase
{
    public override async Task UninstallAsync()
    {
        await DeleteSettingsAsync<Configuration.ChitrioLocaleSettings>();
        await base.UninstallAsync();
    }
}
