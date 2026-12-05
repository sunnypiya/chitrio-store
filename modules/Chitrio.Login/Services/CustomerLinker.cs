using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Security;

namespace Chitrio.Login.Services;

public sealed record LinkResult(Customer Customer, string Error, bool Created);

/// <summary>
/// Finds or creates the shop customer for a broker-proved identity.
///  1. A login record we made before (provider Chitrio.Google + Google subject, or Chitrio.Phone + E.164) wins.
///  2. Google only: a customer with the same email is linked ONLY when that email is verified on this shop (activated
///     through the shop's email check, or already linked to the shop's own Google login). An unverified match is NEVER
///     merged: the person is asked to log in with the password once (pre-hijack protection).
///  3. Phone: a phone typed at checkout or in an address is not a proof, so there is no matching beyond step 1.
///  4. Otherwise a new registered customer (no password). Staff accounts (any back-office access) never sign in here.
/// </summary>
public class CustomerLinker
{
    public const string GoogleProvider = "Chitrio.Google";
    public const string PhoneProvider = "Chitrio.Phone";

    private readonly SmartDbContext _db;
    private readonly UserManager<Customer> _users;
    private readonly IPermissionService _permissions;
    private readonly CustomerSettings _customerSettings;

    public CustomerLinker(SmartDbContext db, UserManager<Customer> users, IPermissionService permissions, CustomerSettings customerSettings)
    {
        _db = db; _users = users; _permissions = permissions; _customerSettings = customerSettings;
    }

    async Task<string> RefuseAsync(Customer c)
    {
        if (c.Deleted || c.IsSystemAccount) return "disabled";
        if (c.IsAdmin() || c.IsSuperAdmin() || await _permissions.AuthorizeAsync(Permissions.System.AccessBackend, c)) return "staff";
        if (!c.Active) return "disabled";
        return null;
    }

    async Task<bool> EmailVerifiedHereAsync(Customer c)
    {
        if (!c.IsRegistered()) return false;
        // Already proved this email with the shop's own Google login (Smartstore.Google.Auth).
        if (await _db.ExternalAuthenticationRecords.AnyAsync(x => x.CustomerId == c.Id && (x.ProviderSystemName == "Smartstore.GoogleAuth" || x.ProviderSystemName == GoogleProvider)
                && x.Email == c.Email))
            return true;
        // Activated through the shop's email-validation step (the token is removed on activation).
        return _customerSettings.UserRegistrationType == UserRegistrationType.EmailValidation && c.Active
            && string.IsNullOrEmpty(c.GenericAttributes.AccountActivationToken);
    }

    public async Task<LinkResult> ResolveAsync(LoginIdentity id)
    {
        string provider = id.Method == "google" ? GoogleProvider : PhoneProvider;
        string key = id.Method == "google" ? id.Subject : id.Phone;

        var linked = await _users.FindByLoginAsync(provider, key);
        if (linked != null)
        {
            var why = await RefuseAsync(linked);
            return why != null ? new(null, why, false) : new(linked, null, false);
        }

        if (id.Method == "google")
        {
            var byEmail = await _users.FindByEmailAsync(id.Email);
            if (byEmail != null)
            {
                var why = await RefuseAsync(byEmail);
                if (why != null) return new(null, why, false);
                if (!await EmailVerifiedHereAsync(byEmail)) return new(null, "exists", false);
                await _users.AddLoginAsync(byEmail, new UserLoginInfo(provider, key, "Google"));
                return new(byEmail, null, false);
            }
        }

        if (_customerSettings.UserRegistrationType == UserRegistrationType.Disabled) return new(null, "closed", false);

        string email = id.Method == "google" ? id.Email : AssertionVerifier.PlaceholderEmail(id.Phone);
        var (first, last) = AssertionVerifier.SplitName(id.Name);
        var customer = new Customer
        {
            Email = email,
            Username = email,
            FirstName = first,
            LastName = last,
            FullName = id.Name,
            PasswordFormat = _customerSettings.DefaultPasswordFormat,
            Active = _customerSettings.UserRegistrationType != UserRegistrationType.AdminApproval,
            CreatedOnUtc = DateTime.UtcNow,
            LastActivityDateUtc = DateTime.UtcNow,
        };
        var created = await _users.CreateAsync(customer);
        if (!created.Succeeded) return new(null, "failed", false);
        await _users.AddLoginAsync(customer, new UserLoginInfo(provider, key, id.Method == "google" ? "Google" : "Mobile"));

        var registered = await _db.CustomerRoles.Where(x => x.SystemName == SystemCustomerRoleNames.Registered).FirstOrDefaultAsync();
        await _users.AddToRoleAsync(customer, registered.Name);
        var extra = _customerSettings.RegisterCustomerRoleId ?? 0;
        if (extra != 0 && extra != registered.Id && await _db.CustomerRoles.FindByIdAsync(extra, false) is { } role)
            await _users.AddToRoleAsync(customer, role.Name);
        await _users.RemoveFromRoleAsync(customer, SystemCustomerRoleNames.Guests);

        if (id.Phone != null) customer.GenericAttributes.Phone = id.Phone;
        await _db.SaveChangesAsync();

        if (!customer.Active) return new(null, "approval", true);
        return new(customer, null, true);
    }
}
