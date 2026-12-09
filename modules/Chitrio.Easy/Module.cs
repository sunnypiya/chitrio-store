global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using Chitrio.Easy.Services;
using Chitrio.Easy.Settings;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Security;
using Smartstore.Engine.Modularity;

namespace Chitrio.Easy;

/// <summary>
/// Easy mode: a small, phone-first owner app at /easy (Hindi + English). It has its own pages and never changes the
/// normal admin. Adds the "Shop Owner" role: people in it can use /easy (and the product AI buttons) but not the full admin.
/// </summary>
internal class Module : ModuleBase
{
    private readonly SmartDbContext _db;

    private readonly ISettingService _settingService;

    public Module(SmartDbContext db, ISettingService settingService)
    {
        _db = db;
        _settingService = settingService;
    }

    public override async Task InstallAsync(ModuleInstallationContext context)
    {
        await ImportLanguageResourcesAsync();
        await TrySaveSettingsAsync(new EasySettings { SummaryToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant() });
        await EnsureShopOwnerRoleAsync();
        await base.InstallAsync(context);
    }

    public override async Task UninstallAsync()
    {
        await DeleteLanguageResourcesAsync();
        await DeleteSettingsAsync<EasySettings>();
        await DeleteSettingsAsync<EasySeasonLimitSettings>();
        await DeleteSettingsAsync<EasyCartCapSettings>();
        // The role is kept on purpose: deleting it would silently drop the owner's account out of every group.
        await base.UninstallAsync();
    }

    private async Task EnsureShopOwnerRoleAsync()
    {
        var role = await _db.CustomerRoles.FirstOrDefaultAsync(x => x.SystemName == EasyPermissionProvider.ShopOwnerRole);
        if (role == null)
        {
            role = new CustomerRole { SystemName = EasyPermissionProvider.ShopOwnerRole, Active = true };
            _db.CustomerRoles.Add(role);
        }
        role.Name = "Shop Owner";
        role.Active = true;
        role.IsSystemRole = false;
        await _db.SaveChangesAsync();

        // Core permissions a Shop Owner needs besides /easy: every Easy action checks them (see EasyAccess), and the
        // Chitrio AI photo button checks the product ones.
        await EasyOwnerGrants.EnsureAsync(_db, role, EasyOwnerGrants.OwnerCorePermissions.Append(EasyPermissions.Self));
        await _settingService.ApplySettingAsync(EasyOwnerGrants.VersionKey, EasyOwnerGrants.Version);
        await _db.SaveChangesAsync();
    }
}
