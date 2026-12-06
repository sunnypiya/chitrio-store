using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Chitrio.Locale.Core;
using Chitrio.Locale.Models;
using Chitrio.Locale.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Identity;
using Smartstore.Core.Messaging;
using Smartstore.Net.Mail;
using Smartstore.Web.Controllers;

namespace Chitrio.Locale.Controllers;

/// <summary>
/// Three plain pages for the shop owner (phone first): Sales tax, Shipping rates, Email alerts.
/// Open to administrators and to the Shop Owner role of the owner app (permission "chitrioeasy").
/// </summary>
[AutoValidateAntiforgeryToken]
public class LocaleController : ModuleController
{
    private const string OwnerPermission = "chitrioeasy";
    private const string PlaceholderHost = "smtp.mail.com";

    private readonly SmartDbContext _db;
    private readonly ISettingService _settings;
    private readonly RawTables _raw;
    private readonly IMailService _mail;

    public LocaleController(SmartDbContext db, ISettingService settings, RawTables raw, IMailService mail)
    {
        _db = db;
        _settings = settings;
        _raw = raw;
        _mail = mail;
    }

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        var customer = Services.WorkContext.CurrentCustomer;
        if (!customer.IsRegistered())
        {
            context.Result = Redirect("/login?returnUrl=" + Uri.EscapeDataString(Request.Path + Request.QueryString));
            return;
        }
        if (!customer.IsAdmin() && !await Services.Permissions.AuthorizeAsync(OwnerPermission))
        {
            context.Result = new ContentResult { StatusCode = 403, ContentType = "text/plain", Content = "This page is for the shop owner." };
            return;
        }
        await next();
    }

    // ------------------------------------------------------------------------------------------ helpers

    private Task Set<T>(string key, T value) => _settings.ApplySettingAsync(key, value, 0);
    private Task<T> Get<T>(string key, T fallback = default) => _settings.GetSettingByKeyAsync(key, fallback, 0);

    private IActionResult Back(string page, string message, bool bad = false)
    {
        TempData["chl.flash"] = message;
        TempData["chl.bad"] = bad ? "1" : "";
        return Redirect("/chitrio/locale" + (page.HasValue() ? "/" + page : ""));
    }

    private async Task<T> PageAsync<T>(string title) where T : LocalePage, new()
    {
        var code = (await Get<string>("ChitrioLocaleSettings.CountryCode")).NullEmpty()?.ToUpperInvariant() ?? "IN";
        CountryPack pack = null;
        if (code != "IN")
        {
            pack = PackParser.Parse(await Get<string>("ChitrioLocaleSettings.PackJson"), out _) ?? PackCatalog.Load(code, out _);
        }
        var m = new T
        {
            Title = title,
            ShopName = (Services.StoreContext.CurrentStore?.Name ?? "").Replace("(Demo)", "").Trim(),
            Pack = pack,
            CurrencyCode = pack?.Currency.Primary ?? Services.WorkContext.WorkingCurrency?.CurrencyCode,
            HasEasy = System.IO.File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Chitrio.Easy", "module.json")),
            Flash = TempData["chl.flash"] as string,
            FlashBad = (TempData["chl.bad"] as string) == "1"
        };
        if (pack != null) m.CountryName = pack.Name;
        return m;
    }

    private async Task<Smartstore.Core.Common.Country> CountryAsync(CountryPack pack)
        => pack == null ? null : await _db.Countries.AsNoTracking().FirstOrDefaultAsync(x => x.TwoLetterIsoCode == pack.Country);

    private string Money(decimal amount, CountryPack pack)
    {
        try { return amount.ToString(pack.Currency.Format, CultureInfo.GetCultureInfo(pack.Currency.DisplayLocale)); }
        catch { return amount.ToString("0.00", CultureInfo.InvariantCulture) + " " + pack.Currency.Primary; }
    }

    private async Task<int> TaxCategoryIdAsync(CountryPack pack)
    {
        var id = await Get<int>("TaxSettings.ShippingTaxClassId");
        if (id > 0 && await _db.TaxCategories.AnyAsync(x => x.Id == id)) return id;
        return await _db.TaxCategories.Where(x => x.Name == pack.Tax.Category).Select(x => x.Id).FirstOrDefaultAsync();
    }

    // ------------------------------------------------------------------------------------------ home

    [HttpGet, Route("chitrio/locale")]
    public async Task<IActionResult> Index()
    {
        var m = await PageAsync<HomeModel>("Tax, shipping and email");
        m.Back = m.HasEasy ? "/easy/shop" : "/admin";
        if (m.Pack != null)
        {
            var country = await CountryAsync(m.Pack);
            m.TaxRows = country == null ? 0 : await _raw.TaxRowCountAsync(country.Id);
            var mode = await Get<string>("ChitrioLocaleSettings.ShippingMode");
            var std = await _db.ShippingMethods.AsNoTracking().FirstOrDefaultAsync(x => x.Name == m.Pack.Shipping.StandardName);
            m.ShippingLine = mode == "weight" ? "By weight" : std == null ? "Not set" : Money(await Get<decimal>(PackApplier.FlatRateKey(std.Id)), m.Pack) + " flat rate";
        }
        var account = await DefaultAccountAsync(false);
        m.EmailReady = account != null && account.Host.HasValue() && account.Host != PlaceholderHost;
        return View(m);
    }

    // ------------------------------------------------------------------------------------------ sales tax

    [HttpGet, Route("chitrio/locale/tax")]
    public async Task<IActionResult> Tax()
    {
        var m = await PageAsync<TaxModel>("Sales tax");
        if (m.Pack == null) return View(m);
        var p = m.Pack;
        m.Title = p.Tax.Engine switch { "vat_inclusive" => "VAT", "gst_hst_ca" => "GST / HST", _ => "Sales tax" };
        m.Inclusive = p.Currency.PricesIncludeTax;
        m.OneRate = p.Tax.Engine == "vat_inclusive";
        m.StateLabel = p.Label("state", "State");
        var country = await CountryAsync(p);
        var states = await _db.StateProvinces.AsNoTracking().Where(x => x.CountryId == country.Id && x.Published).OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync();
        var rows = await _raw.TaxRowsAsync(country.Id);
        m.Lines = rows.Select(r => new TaxLine
        {
            Id = r.Id,
            Rate = r.Percentage,
            Place = r.StateProvinceId == 0 ? "All of " + p.Name : states.FirstOrDefault(s => s.Id == r.StateProvinceId)?.Name ?? "(removed " + m.StateLabel.ToLowerInvariant() + ")"
        }).OrderBy(x => x.Place.StartsWith("All of") ? 0 : 1).ThenBy(x => x.Place).ToList();
        var used = rows.Select(r => r.StateProvinceId).ToHashSet();
        m.States = states.Where(s => !used.Contains(s.Id)).Select(s => (s.Id, s.Name)).ToList();
        var sample = m.Lines.FirstOrDefault(x => x.Rate > 0);
        if (sample != null)
        {
            var (net, tax, gross) = m.Inclusive ? TaxMath.TakeOut(100m, sample.Rate) : TaxMath.AddOnTop(100m, sample.Rate);
            m.Example = m.Inclusive
                ? $"Example: a {Money(gross, p)} item already includes {Money(tax, p)} tax ({sample.Rate:0.####}%)."
                : $"Example: a {Money(net, p)} order shipped to {sample.Place} gets {Money(tax, p)} tax added ({sample.Rate:0.####}%), total {Money(gross, p)}.";
        }
        return View(m);
    }

    [HttpPost, Route("chitrio/locale/tax/add")]
    public async Task<IActionResult> TaxAdd(int stateId, string rate)
    {
        var m = await PageAsync<TaxModel>("");
        if (m.Pack == null) return Back("tax", "Not available for this shop.", true);
        var pct = TaxMath.ParseRate(rate);
        if (pct == null) return Back("tax", "Please type the rate as a number between 0 and 30, for example 8.25", true);
        var country = await CountryAsync(m.Pack);
        string place = "All of " + m.Pack.Name;
        if (stateId != 0)
        {
            var st = await _db.StateProvinces.AsNoTracking().FirstOrDefaultAsync(x => x.Id == stateId && x.CountryId == country.Id);
            if (st == null) return Back("tax", "Please pick a " + m.Pack.Label("state", "State").ToLowerInvariant() + " from the list.", true);
            place = st.Name;
        }
        var cat = await TaxCategoryIdAsync(m.Pack);
        if (cat == 0) return Back("tax", "Tax is not set up for this shop yet. Please contact support.", true);
        await _raw.SetTaxRateAsync(cat, country.Id, stateId, pct.Value);
        return Back("tax", $"Saved: {place} {pct.Value:0.####}%");
    }

    [HttpPost, Route("chitrio/locale/tax/remove")]
    public async Task<IActionResult> TaxRemove(int id)
    {
        var m = await PageAsync<TaxModel>("");
        if (m.Pack == null) return Back("tax", "Not available for this shop.", true);
        var country = await CountryAsync(m.Pack);
        await _raw.DeleteTaxRowAsync(id, country.Id);
        return Back("tax", "Removed. No tax is charged there now.");
    }

    // ------------------------------------------------------------------------------------------ shipping

    [HttpGet, Route("chitrio/locale/shipping")]
    public async Task<IActionResult> Shipping()
    {
        var m = await PageAsync<ShippingModel>("Shipping rates");
        if (m.Pack == null) return View(m);
        var p = m.Pack;
        m.StandardName = p.Shipping.StandardName; m.PickupName = p.Shipping.PickupName; m.WeightUnit = p.Units.Weight;
        var methods = await _db.ShippingMethods.AsNoTracking().ToListAsync();
        var std = methods.FirstOrDefault(x => x.Name == p.Shipping.StandardName);
        m.Pickup = methods.Any(x => x.Name == p.Shipping.PickupName);
        if (std != null)
        {
            m.FlatRate = await Get<decimal>(PackApplier.FlatRateKey(std.Id));
            var rows = await _raw.WeightRowsAsync(std.Id);
            m.Bands = rows.Select(r => new WeightBand { UpTo = r.ToWeight >= 999999m ? 0m : r.ToWeight, Price = r.Amount }).ToList();
        }
        m.FreeAbove = await Get<bool>("ShippingSettings.FreeShippingOverXEnabled") ? await Get<decimal>("ShippingSettings.FreeShippingOverXValue") : 0m;
        m.ByWeight = await Get<string>("ChitrioLocaleSettings.ShippingMode") == "weight";
        return View(m);
    }

    [HttpPost, Route("chitrio/locale/shipping")]
    public async Task<IActionResult> ShippingSave(string flatRate, string freeAbove, bool pickup, bool byWeight, string[] bandUpTo, string[] bandPrice, string heavierPrice)
    {
        var m = await PageAsync<ShippingModel>("");
        if (m.Pack == null) return Back("shipping", "Not available for this shop.", true);
        var p = m.Pack;
        var flat = ShippingMath.ParseMoney(flatRate);
        if (flat == null) return Back("shipping", "Please type the shipping price as a number, for example 5.00", true);
        var free = freeAbove.IsEmpty() ? 0m : ShippingMath.ParseMoney(freeAbove);
        if (free == null) return Back("shipping", "Please type the free shipping amount as a number, or leave it empty.", true);

        var std = await _db.ShippingMethods.FirstOrDefaultAsync(x => x.Name == p.Shipping.StandardName);
        if (std == null)
        {
            std = new ShippingMethod { Name = p.Shipping.StandardName, DisplayOrder = 0 };
            _db.ShippingMethods.Add(std);
            await _db.SaveChangesAsync();
        }
        var pick = await _db.ShippingMethods.FirstOrDefaultAsync(x => x.Name == p.Shipping.PickupName);
        if (pickup && pick == null)
        {
            pick = new ShippingMethod { Name = p.Shipping.PickupName, DisplayOrder = 1, IgnoreCharges = true };
            _db.ShippingMethods.Add(pick);
            await _db.SaveChangesAsync();
        }
        else if (!pickup && pick != null)
        {
            await _settings.RemoveSettingAsync(PackApplier.FlatRateKey(pick.Id), 0);
            await _raw.ReplaceWeightRowsAsync(pick.Id, new List<WeightBand>());
            _db.ShippingMethods.Remove(pick);
            pick = null;
        }
        if (pick != null) await Set(PackApplier.FlatRateKey(pick.Id), 0m);

        await Set(PackApplier.FlatRateKey(std.Id), flat.Value);
        await Set("ShippingSettings.FreeShippingOverXEnabled", free.Value > 0);
        await Set("ShippingSettings.FreeShippingOverXValue", free.Value);

        var note = "";
        if (byWeight)
        {
            var bands = new List<WeightBand>();
            for (var i = 0; i < Math.Min(bandUpTo?.Length ?? 0, bandPrice?.Length ?? 0); i++)
            {
                var up = ShippingMath.ParseMoney(bandUpTo[i]); var pr = ShippingMath.ParseMoney(bandPrice[i]);
                if (up is > 0 && pr != null) bands.Add(new WeightBand { UpTo = up.Value, Price = pr.Value });
            }
            bands = ShippingMath.CleanBands(bands);
            var heavier = ShippingMath.ParseMoney(heavierPrice) ?? (bands.Count > 0 ? bands[^1].Price : flat.Value);
            bands.Add(new WeightBand { UpTo = (bands.Count > 0 ? bands[^1].UpTo : 0m) + 1m, Price = heavier });
            await _raw.ReplaceWeightRowsAsync(std.Id, bands);
            await Set("ShippingSettings.ActiveShippingRateComputationMethodSystemNames", PackApplier.WeightShipping);
            await Set("ChitrioLocaleSettings.ShippingMode", "weight");
            note = " Shipping is now charged by weight.";
        }
        else
        {
            await Set("ShippingSettings.ActiveShippingRateComputationMethodSystemNames", PackApplier.FlatShipping);
            await Set("ChitrioLocaleSettings.ShippingMode", "flat");
        }
        await _db.SaveChangesAsync();
        return Back("shipping", "Saved." + note);
    }

    // ------------------------------------------------------------------------------------------ email alerts

    private async Task<EmailAccount> DefaultAccountAsync(bool tracked)
    {
        var id = await Get<int>("EmailAccountSettings.DefaultEmailAccountId");
        var q = tracked ? _db.EmailAccounts : _db.EmailAccounts.AsNoTracking();
        return (id > 0 ? await q.FirstOrDefaultAsync(x => x.Id == id) : null) ?? await q.OrderBy(x => x.Id).FirstOrDefaultAsync();
    }

    private static bool IsEmail(string s) => s.HasValue() && s.Length <= 200 && Regex.IsMatch(s, @"^[^@\s<>]+@[^@\s<>]+\.[^@\s<>]+$");

    [HttpGet, Route("chitrio/locale/email")]
    public async Task<IActionResult> Email()
    {
        var m = await PageAsync<EmailModel>("Email alerts");
        var a = await DefaultAccountAsync(false);
        if (a != null)
        {
            m.Ready = a.Host.HasValue() && a.Host != PlaceholderHost;
            m.Host = m.Ready ? a.Host : ""; m.Port = m.Ready ? a.Port : 587; m.Username = a.Username;
            m.HasPassword = a.Password.HasValue() && m.Ready; m.FromAddress = a.Email; m.FromName = a.DisplayName;
        }
        m.AlertTo = await Get<string>("ChitrioLocaleSettings.OwnerAlertEmail");
        var recent = await _db.QueuedEmails.AsNoTracking().OrderByDescending(x => x.Id).Take(6).Select(x => new { x.Subject, x.To, x.CreatedOnUtc, x.SentOnUtc, x.SentTries }).ToListAsync();
        m.Recent = recent.Select(x => new MailLine { Subject = x.Subject, To = x.To, Created = x.CreatedOnUtc, Sent = x.SentOnUtc != null, Tries = x.SentTries }).ToList();
        m.Waiting = await _db.QueuedEmails.CountAsync(x => x.SentOnUtc == null);
        return View(m);
    }

    [HttpPost, Route("chitrio/locale/email")]
    public async Task<IActionResult> EmailSave(string host, int port, string username, string password, string fromAddress, string fromName, string alertTo, string send)
    {
        host = host?.Trim(); username = username?.Trim(); fromAddress = fromAddress?.Trim(); fromName = fromName?.Trim(); alertTo = alertTo?.Trim();
        if (host.IsEmpty() || host.Length > 200 || !Regex.IsMatch(host, @"^[A-Za-z0-9.-]+$")) return Back("email", "Please type the mail server name, for example smtp.gmail.com", true);
        if (port < 1 || port > 65535) return Back("email", "Please type the port number your email provider gave you (usually 587 or 465).", true);
        if (!IsEmail(fromAddress)) return Back("email", "Please type the email address your shop sends from.", true);
        if (alertTo.HasValue() && !IsEmail(alertTo)) return Back("email", "Please check the email address for order alerts.", true);

        var a = await DefaultAccountAsync(true);
        if (a == null)
        {
            a = new EmailAccount();
            _db.EmailAccounts.Add(a);
        }
        a.Host = host; a.Port = port; a.Username = username; a.Email = fromAddress;
        a.DisplayName = fromName.NullEmpty() ?? (Services.StoreContext.CurrentStore?.Name ?? "").Replace("(Demo)", "").Trim();
        if (password.HasValue()) a.Password = password;   // empty = keep the saved one; it is never sent back to the browser
        a.UseDefaultCredentials = false;
        a.MailSecureOption = MailSecureOption.Auto;
#pragma warning disable CS0618
        a.EnableSsl = port != 25;
#pragma warning restore CS0618
        await _db.SaveChangesAsync();
        await Set("EmailAccountSettings.DefaultEmailAccountId", a.Id);

        // Owner alerts: Smartstore sends them to the account's own address unless another one is given here.
        var before = await Get<string>("ChitrioLocaleSettings.OwnerAlertEmail");
        var to = alertTo.HasValue() && !alertTo.EqualsNoCase(fromAddress) ? alertTo : PackApplier.DefaultOwnerTo;
        foreach (var t in await _db.MessageTemplates.Where(x => x.To == PackApplier.DefaultOwnerTo || (before != null && before != "" && x.To == before)).ToListAsync()) t.To = to;
        await Set("ChitrioLocaleSettings.OwnerAlertEmail", alertTo ?? "");
        foreach (var t in await _db.MessageTemplates.Where(x => x.Name == "OrderPlaced.StoreOwnerNotification" || x.Name == "OrderPlaced.CustomerNotification").ToListAsync()) t.IsActive = true;
        await _db.SaveChangesAsync();

        if (send != "test") return Back("email", "Saved. New orders will send an email to you and to the buyer.");

        var target = alertTo.NullEmpty() ?? fromAddress;
        try
        {
            using var msg = new MailMessage(target, "Test email from " + a.DisplayName, "<p>Good news: your shop can send email. You and your buyers will get an email for every new order.</p>", a.Email);
            using var client = await _mail.ConnectAsync(a, 15000);
            await client.SendAsync(msg);
            return Back("email", "Saved. A test email was sent to " + target + ". Please check the inbox (and the spam folder).");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Chitrio.Locale: test email failed");
            var why = ex.GetBaseException().Message;
            if (password.HasValue()) why = why.Replace(password, "***");
            return Back("email", "Saved, but the test email could not be sent: " + why.Truncate(220), true);
        }
    }
}
