using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Security;
using Smartstore.Engine.Initialization;

namespace Chitrio.Easy.Services;

/// <summary>
/// The core permissions the Shop Owner role needs so that Easy mode works for owners exactly as before the per-action
/// checks (<see cref="EasyAccess"/>): products read/create/update/delete, orders read/update, settings update (My shop).
/// Owners have no backend access, so these do not open the full admin to them.
/// </summary>
public static class EasyOwnerGrants
{
    /// <summary>Bump when <see cref="Permissions"/> grows; the initializer then runs once more per shop.</summary>
    public const int Version = 1;
    public const string VersionKey = "EasySettings.OwnerGrantsVersion";

    public static readonly string[] OwnerCorePermissions =
    {
        Smartstore.Core.Security.Permissions.Catalog.Product.Read,
        Smartstore.Core.Security.Permissions.Catalog.Product.Update,
        Smartstore.Core.Security.Permissions.Catalog.Product.Create,
        Smartstore.Core.Security.Permissions.Catalog.Product.Delete,
        Smartstore.Core.Security.Permissions.Order.Read,
        Smartstore.Core.Security.Permissions.Order.Update,
        Smartstore.Core.Security.Permissions.Configuration.Setting.Update,
    };

    /// <summary>
    /// Adds an "allow" for each owner permission the Shop Owner role has no rule for yet. A rule a shop set on purpose
    /// (allow or deny) is never changed, other roles are never touched. Returns the number of rules added.
    /// </summary>
    public static async Task<int> EnsureAsync(SmartDbContext db, CustomerRole role, IEnumerable<string> systemNames)
    {
        var wanted = systemNames.ToArray();
        var perms = await db.PermissionRecords.Where(x => wanted.Contains(x.SystemName)).ToListAsync();
        var have = await db.PermissionRoleMappings.Where(x => x.CustomerRoleId == role.Id).Select(x => x.PermissionRecordId).ToListAsync();
        int added = 0;
        foreach (var p in perms.Where(p => !have.Contains(p.Id)))
        {
            db.PermissionRoleMappings.Add(new PermissionRoleMapping { CustomerRoleId = role.Id, PermissionRecordId = p.Id, Allow = true });
            added++;
        }
        if (added > 0) await db.SaveChangesAsync();
        return added;
    }
}

/// <summary>
/// Existing shops (installed before the per-action checks): gives the Shop Owner role its owner permissions once
/// (per <see cref="EasyOwnerGrants.Version"/>), then never again, so later changes a shop makes in the admin stay.
/// Never breaks start-up: errors are logged and the next start tries again.
/// </summary>
internal class EasyOwnerGrantsInitializer : IApplicationInitializer
{
    private readonly SmartDbContext _db;
    private readonly ISettingService _settings;

    public EasyOwnerGrantsInitializer(SmartDbContext db, ISettingService settings)
    {
        _db = db;
        _settings = settings;
    }

    public ILogger Logger { get; set; } = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    // After InstallPermissionsInitializer (Order 0): the permission records exist by then.
    public int Order => 100;
    public bool ThrowOnError => false;
    public int MaxAttempts => 1;

    public async Task InitializeAsync(HttpContext httpContext)
    {
        if (await _settings.GetSettingByKeyAsync(EasyOwnerGrants.VersionKey, 0) >= EasyOwnerGrants.Version) return;
        var role = await _db.CustomerRoles.FirstOrDefaultAsync(x => x.SystemName == EasyPermissionProvider.ShopOwnerRole);
        if (role != null)
        {
            var added = await EasyOwnerGrants.EnsureAsync(_db, role, EasyOwnerGrants.OwnerCorePermissions);
            Logger.LogInformation("Chitrio.Easy: Shop Owner role got {Count} owner permission(s) (v{Version}).", added, EasyOwnerGrants.Version);
        }
        await _settings.ApplySettingAsync(EasyOwnerGrants.VersionKey, EasyOwnerGrants.Version);
        await _db.SaveChangesAsync();
    }

    public Task OnFailAsync(Exception exception, bool willRetry)
    {
        Logger.LogError(exception, "Chitrio.Easy: owner permissions were not added; Easy mode keeps working, owners may miss delete/settings until the next start.");
        return Task.CompletedTask;
    }
}
