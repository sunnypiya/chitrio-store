global using System;
global using System.Collections.Generic;
global using System.Linq;
global using System.Threading.Tasks;
global using Smartstore;
global using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using Chitrio.Easy.Settings;
using Microsoft.EntityFrameworkCore;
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
    // Core permissions a Shop Owner needs besides /easy (Chitrio AI photo button checks these).
    private static readonly string[] OwnerCorePermissions =
    {
        Permissions.Catalog.Product.Read, Permissions.Catalog.Product.Update, Permissions.Catalog.Product.Create,
        Permissions.Order.Read, Permissions.Order.Update,
    };

    private readonly SmartDbContext _db;

    public Module(SmartDbContext db) => _db = db;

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

        var wanted = OwnerCorePermissions.Append(EasyPermissions.Self).ToArray();
        var perms = await _db.PermissionRecords.Where(x => wanted.Contains(x.SystemName)).ToListAsync();
        var have = await _db.PermissionRoleMappings.Where(x => x.CustomerRoleId == role.Id).Select(x => x.PermissionRecordId).ToListAsync();
        foreach (var p in perms.Where(p => !have.Contains(p.Id)))
        {
            _db.PermissionRoleMappings.Add(new PermissionRoleMapping { CustomerRoleId = role.Id, PermissionRecordId = p.Id, Allow = true });
        }
        await _db.SaveChangesAsync();
    }
}
