using Smartstore.Core.Identity;
using Smartstore.Core.Security;

namespace Chitrio.Easy;

/// <summary>"chitrio.easy" opens the owner app at /easy. Granted to Administrators and the Shop Owner role.</summary>
internal static class EasyPermissions
{
    public const string Self = "chitrioeasy";
    public const string Read = "chitrioeasy.read";
    public const string Update = "chitrioeasy.update";
}

internal class EasyPermissionProvider : IPermissionProvider
{
    public const string ShopOwnerRole = "ShopOwner";

    public IEnumerable<PermissionRecord> GetPermissions()
        => PermissionHelper.GetPermissions(typeof(EasyPermissions)).Select(x => new PermissionRecord { SystemName = x });

    public IEnumerable<DefaultPermissionRecord> GetDefaultPermissions() => new[]
    {
        new DefaultPermissionRecord
        {
            CustomerRoleSystemName = SystemCustomerRoleNames.Administrators,
            PermissionRecords = new[] { new PermissionRecord { SystemName = EasyPermissions.Self } }
        },
        new DefaultPermissionRecord
        {
            CustomerRoleSystemName = ShopOwnerRole,
            PermissionRecords = new[] { new PermissionRecord { SystemName = EasyPermissions.Self } }
        }
    };
}
