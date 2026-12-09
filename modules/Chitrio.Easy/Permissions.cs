using Smartstore.Core.Identity;
using Smartstore.Core.Security;

namespace Chitrio.Easy;

/// <summary>"chitrioeasy" opens the owner app at /easy. Granted to Administrators and the Shop Owner role.</summary>
internal static class EasyPermissions
{
    public const string Self = "chitrioeasy";
    public const string Read = "chitrioeasy.read";
    public const string Update = "chitrioeasy.update";

    /// <summary>
    /// "Land in Easy mode after login" for roles other than Shop Owner (e.g. a counter role that works orders in Easy).
    /// A root permission on purpose: it does not inherit from "chitrioeasy", so nobody has it unless a shop grants it.
    /// The person still needs "chitrioeasy" to open Easy, and each Easy action still checks its core permission.
    /// </summary>
    public const string Entry = "chitrioeasyentry";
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
