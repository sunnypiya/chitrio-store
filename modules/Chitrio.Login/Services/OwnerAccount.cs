using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;

namespace Chitrio.Login.Services;

/// <summary>
/// The shop account an owner link signs in: the shop's first administrator (the account made when the shop was set up).
/// One shop = one owner business, so owner, manager and Chitrio support all land on that account for now; separate
/// staff accounts with their own roles come with the staff work. Never a deleted, inactive or system account.
/// </summary>
public class OwnerAccount
{
    private readonly SmartDbContext _db;

    public OwnerAccount(SmartDbContext db) { _db = db; }

    public Task<Customer> FindAsync() =>
        _db.Customers
            .Where(c => !c.Deleted && c.Active && !c.IsSystemAccount
                && c.CustomerRoleMappings.Any(m => m.CustomerRole.Active && m.CustomerRole.SystemName == SystemCustomerRoleNames.Administrators))
            .OrderBy(c => c.Id)
            .FirstOrDefaultAsync();
}
