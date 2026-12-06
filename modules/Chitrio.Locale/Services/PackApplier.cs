using System.IO;
using Chitrio.Locale.Configuration;
using Chitrio.Locale.Core;
using Smartstore.Caching;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Checkout.Tax;
using Smartstore.Core.Common;
using Smartstore.Core.Content.Menus;
using Smartstore.Core.Content.Topics;
using Smartstore.Core.Seo;
using Smartstore.Core.Stores;
using Smartstore.Data.Caching;

namespace Chitrio.Locale.Services;

/// <summary>
/// Turns a country pack into native Smartstore set-up. Safe to run again: what the owner changed later
/// (tax rows, shipping price, own legal text) is kept as long as the country stays the same.
/// </summary>
public class PackApplier
{
    public const string TaxProvider = "Tax.CountryStateZip";
    public const string FlatShipping = "Shipping.FixedRate";
    public const string WeightShipping = "Smartstore.ShippingByWeight";
    public const string PayAtPickup = "Payments.PayInStore";
    public const string DefaultOwnerTo = "{{ Email.DisplayName }} <{{ Email.Email }}>";

    private static readonly Dictionary<string, string> GatewayNames = new()
    {
        ["stripe"] = "Payments.StripeElements",
        ["paypal"] = "Payments.PayPalStandard",
        ["razorpay"] = "Payments.Razorpay"
    };

    private static readonly string[] StockTaxCategories = { "Tax free", "Books", "Electronics & Software", "Downloadable Products", "Jewelry", "Apparel & Shoes", "Sales tax", "GST/HST", "VAT" };
    private static readonly Dictionary<string, (string System, string Title, string Slug)> LegalTopics = new()
    {
        ["terms"] = ("ConditionsOfUse", "Terms of service", null),
        ["privacy"] = ("PrivacyInfo", "Privacy policy", null),
        ["refund"] = ("RefundInfo", "Returns and refunds", "refund-policy"),
        ["shipping"] = ("ShippingInfo", "Shipping policy", null),
        ["payment"] = ("PaymentInfo", "Payment options", null)
    };

    private readonly SmartDbContext _db;
    private readonly ISettingService _settings;
    private readonly IStoreContext _storeContext;
    private readonly IUrlService _urlService;
    private readonly ICacheManager _cache;
    private readonly IDbCache _dbCache;
    private readonly RawTables _raw;
    private readonly ILogger<PackApplier> _logger;

    public PackApplier(SmartDbContext db, ISettingService settings, IStoreContext storeContext, IUrlService urlService, ICacheManager cache, RawTables raw, ILogger<PackApplier> logger)
    {
        _db = db;
        _settings = settings;
        _storeContext = storeContext;
        _urlService = urlService;
        _cache = cache;
        _dbCache = ((Microsoft.EntityFrameworkCore.Infrastructure.IInfrastructure<IServiceProvider>)db).Instance.GetService(typeof(IDbCache)) as IDbCache;
        _raw = raw;
        _logger = logger;
    }

    public static string LegalDir => Path.Combine(AppContext.BaseDirectory, "Modules", "Chitrio.Locale", "Legal");

    private Task Set<T>(string key, T value) => _settings.ApplySettingAsync(key, value, 0);

    public async Task<List<string>> ApplyAsync(CountryPack p, bool demo)
    {
        var log = new List<string>();
        var previous = (await _settings.GetSettingByKeyAsync<string>("ChitrioLocaleSettings.CountryCode", null, 0)).NullEmpty()?.ToUpperInvariant();

        if (p.Country == "IN")
        {
            // India is what a Chitrio shop is without any pack. Nothing is read, nothing is written.
            log.Add(previous is null or "IN" ? "India shop: nothing to change" : "this shop runs the " + previous + " pack; a switch back to India is not supported, create an India shop instead");
            return log;
        }

        var switched = !string.Equals(previous, p.Country, StringComparison.OrdinalIgnoreCase);
        var country = await _db.Countries.FirstOrDefaultAsync(x => x.TwoLetterIsoCode == p.Country);
        if (country == null) throw new InvalidOperationException("country " + p.Country + " is not in this shop's country list");

        // ---- 1. currency: one published currency, the shop's primary and exchange currency
        var cur = await _db.Currencies.FirstOrDefaultAsync(x => x.CurrencyCode == p.Currency.Primary);
        if (cur == null)
        {
            cur = new Currency { CurrencyCode = p.Currency.Primary, CreatedOnUtc = DateTime.UtcNow };
            _db.Currencies.Add(cur);
        }
        cur.Name = p.Currency.Name; cur.Rate = 1m; cur.Published = true; cur.DisplayOrder = -1; cur.DisplayLocale = p.Currency.DisplayLocale;
        cur.CustomFormatting = p.Currency.Format; cur.RoundNumDecimals = 2; cur.RoundOrderTotalEnabled = false; cur.UpdatedOnUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        foreach (var other in await _db.Currencies.Where(x => x.Id != cur.Id && x.Published).ToListAsync()) other.Published = false;
        foreach (var store in await _db.Stores.ToListAsync()) { store.DefaultCurrencyId = cur.Id; store.PrimaryExchangeRateCurrencyId = cur.Id; }
        await Set("CurrencySettings.PrimaryCurrencyId", cur.Id);
        await Set("CurrencySettings.PrimaryExchangeCurrencyId", cur.Id);
        await Set("CurrencySettings.AutoUpdateEnabled", false);
        log.Add("currency " + cur.CurrencyCode);

        // ---- 2. countries and states: only the pack country is offered
        foreach (var c in await _db.Countries.ToListAsync()) { var on = c.Id == country.Id; if (c.Published != on) c.Published = on; }
        country.DisplayOrder = 0; country.AllowsBilling = true; country.AllowsShipping = true;
        var states = await _db.StateProvinces.Where(x => x.CountryId == country.Id).ToListAsync();
        var order = states.Count == 0 ? 0 : states.Max(x => x.DisplayOrder);
        foreach (var s in p.States)
        {
            if (states.Any(x => x.Abbreviation == s.Code)) continue;
            var sp = new StateProvince { CountryId = country.Id, Name = s.Name, Abbreviation = s.Code, Published = true, DisplayOrder = ++order };
            _db.StateProvinces.Add(sp); states.Add(sp);
        }
        await _db.SaveChangesAsync();
        await Set("CompanyInformationSettings.CountryId", country.Id);
        log.Add("country " + country.TwoLetterIsoCode + ", " + states.Count + " states");

        // ---- 3. the shop's own address (country only): used for tax and shipping estimates before the buyer gives an address
        var taxAddressId = await _settings.GetSettingByKeyAsync<int>("TaxSettings.DefaultTaxAddressId", 0, 0);
        var shopAddress = taxAddressId > 0 ? await _db.Addresses.FindAsync(taxAddressId) : null;
        if (shopAddress == null)
        {
            shopAddress = new Address { CreatedOnUtc = DateTime.UtcNow };
            _db.Addresses.Add(shopAddress);
        }
        if (shopAddress.CountryId != country.Id) { shopAddress.CountryId = country.Id; shopAddress.StateProvinceId = null; }
        await _db.SaveChangesAsync();
        await Set("TaxSettings.DefaultTaxAddressId", shopAddress.Id);
        await Set("ShippingSettings.ShippingOriginAddressId", shopAddress.Id);

        // ---- 4. tax: display, one tax category, the manual rate table (Smartstore "Tax by region")
        var category = await _db.TaxCategories.FirstOrDefaultAsync(x => x.Name == p.Tax.Category);
        if (category == null)
        {
            category = new TaxCategory { Name = p.Tax.Category, DisplayOrder = 0 };
            _db.TaxCategories.Add(category);
            await _db.SaveChangesAsync();
        }
        var stale = await _db.TaxCategories.Where(x => x.Id != category.Id && (StockTaxCategories.Contains(x.Name) || x.Name.StartsWith("GST "))).ToListAsync();
        _db.TaxCategories.RemoveRange(stale);
        await _db.SaveChangesAsync();
        var keep = await _db.TaxCategories.Select(x => x.Id).ToListAsync();
        var moved = await _db.Products.Where(x => !keep.Contains(x.TaxCategoryId)).ExecuteUpdateAsync(s => s.SetProperty(x => x.TaxCategoryId, category.Id));

        var incl = p.Currency.PricesIncludeTax;
        await Set("TaxSettings.ActiveTaxProviderSystemName", TaxProvider);
        await Set("TaxSettings.TaxDisplayType", incl ? "IncludingTax" : "ExcludingTax");
        await Set("TaxSettings.PricesIncludeTax", incl);
        await Set("TaxSettings.TaxBasedOn", "ShippingAddress");
        await Set("TaxSettings.DisplayTaxSuffix", false);
        await Set("TaxSettings.DisplayTaxRates", false);
        await Set("TaxSettings.HideZeroTax", !incl);
        await Set("TaxSettings.HideTaxInOrderSummary", false);
        await Set("TaxSettings.AllowCustomersToSelectTaxDisplayType", false);
        await Set("TaxSettings.EuVatEnabled", false);
        await Set("TaxSettings.ShippingIsTaxable", p.Tax.ShippingTaxable);
        await Set("TaxSettings.ShippingPriceIncludesTax", incl);
        await Set("TaxSettings.ShippingTaxClassId", category.Id);
        await Set("TaxSettings.PaymentMethodAdditionalFeeIsTaxable", p.Tax.ShippingTaxable);
        await Set("TaxSettings.PaymentMethodAdditionalFeeIncludesTax", incl);
        await Set("TaxSettings.PaymentMethodAdditionalFeeTaxClassId", category.Id);
        await Set("TaxSettings.AuxiliaryServicesTaxingType", "SpecifiedTaxCategory");
        await _db.SaveChangesAsync();

        var hadRows = await _raw.TaxRowCountAsync(country.Id) > 0;
        await _raw.TidyTaxRowsAsync(country.Id, category.Id);
        var seeded = 0;
        if (switched || !hadRows)
        {
            if (switched) foreach (var row in await _raw.TaxRowsAsync(country.Id)) await _raw.DeleteTaxRowAsync(row.Id, country.Id);
            foreach (var r in p.Tax.Rates) seeded += await SeedRate(category.Id, country.Id, states, r, overwrite: true);
        }
        if (demo) foreach (var r in p.Tax.DemoRates) seeded += await SeedRate(category.Id, country.Id, states, r, overwrite: false);
        if (demo && p.Tax.DemoRates.Count > 0 && states.FirstOrDefault(x => x.Abbreviation == p.Tax.DemoRates[0].State) is { } home)
        {
            // Demo shop: it sits in the demo state, so tax and shipping estimates show before the buyer types an address.
            if (shopAddress.StateProvinceId == null) { shopAddress.StateProvinceId = home.Id; await _db.SaveChangesAsync(); }
            if ((await _settings.GetSettingByKeyAsync<string>("CompanyInformationSettings.Region", null, 0)).IsEmpty()) await Set("CompanyInformationSettings.Region", home.Name);
        }
        log.Add("tax " + p.Tax.Engine + " (" + (incl ? "prices include tax" : "tax added at checkout") + "), " + seeded + " rates written, " + moved + " products moved to '" + category.Name + "'");

        foreach (var res in await _db.LocaleStringResources.Where(x => x.ResourceName == "Tax.InclVAT" || x.ResourceName == "Tax.ExclVAT").ToListAsync())
        {
            var v = res.ResourceName == "Tax.InclVAT" ? p.Tax.LabelIncl : p.Tax.LabelExcl;
            if (v.HasValue() && res.ResourceValue != v) { res.ResourceValue = v; res.IsTouched = true; }
        }

        // ---- 5. shipping: "Standard shipping" (flat rate the owner can change) + "Local pickup"; the India pincode provider is not active
        var methods = await _db.ShippingMethods.ToListAsync();
        var standard = methods.FirstOrDefault(x => x.Name == p.Shipping.StandardName) ?? methods.FirstOrDefault(x => x.Name is "By Ground" or "Ground" or "Home delivery");
        if (standard == null) { standard = new ShippingMethod(); _db.ShippingMethods.Add(standard); }
        standard.Name = p.Shipping.StandardName; standard.DisplayOrder = 0;
        var pickup = methods.FirstOrDefault(x => x.Name == p.Shipping.PickupName) ?? methods.FirstOrDefault(x => x.Name.StartsWith("In-Store Pickup") || x.Name == "Pick up at the shop");
        var firstTime = previous == null;
        if (pickup == null && firstTime) { pickup = new ShippingMethod(); _db.ShippingMethods.Add(pickup); }
        if (pickup != null) { pickup.Name = p.Shipping.PickupName; pickup.DisplayOrder = 1; pickup.IgnoreCharges = true; }
        await _db.SaveChangesAsync();

        var mode = await _settings.GetSettingByKeyAsync<string>("ChitrioLocaleSettings.ShippingMode", null, 0);
        if (switched || mode != "weight")
        {
            await Set("ShippingSettings.ActiveShippingRateComputationMethodSystemNames", FlatShipping);
            await Set("ChitrioLocaleSettings.ShippingMode", "flat");
        }
        var rateKey = FlatRateKey(standard.Id);
        if (switched || !await _settings.SettingExistsAsync(rateKey, 0))
        {
            await Set(rateKey, p.Shipping.StandardRate);
            await Set("ShippingSettings.FreeShippingOverXEnabled", p.Shipping.FreeAbove > 0);
            await Set("ShippingSettings.FreeShippingOverXValue", p.Shipping.FreeAbove);
        }
        if (pickup != null) await Set(FlatRateKey(pickup.Id), 0m);
        await Set("ShippingSettings.FreeShippingOverXIncludingTax", incl);
        await Set("ShippingSettings.UseShippingOriginIfShippingAddressMissing", true);
        log.Add("shipping: " + standard.Name + (pickup != null ? " + " + pickup.Name : ""));

        // ---- 6. payments: only the pack's methods are active
        var pay = p.Payments.Gateways.Where(GatewayNames.ContainsKey).Select(g => GatewayNames[g]).ToList();
        if (p.Payments.InstantQr == "upi") pay.Add("Payments.ChitrioUpiQr");
        if (p.Payments.Cod?.Allowed == true) pay.Add("Payments.CashOnDelivery");
        // Demo shop (no gateway keys yet): one offline way to pay so a test order can be completed. Kept on a re-run without "demo".
        if (demo || (!switched && previous != null && await _settings.GetSettingByKeyAsync<bool>("ChitrioLocaleSettings.DemoPayAtPickup", false, 0)))
        {
            pay.Add(PayAtPickup);
            await Set("ChitrioLocaleSettings.DemoPayAtPickup", true);
            foreach (var res in await _db.LocaleStringResources.Where(x => x.ResourceName == "Plugins.FriendlyName.Payments.PayInStore").ToListAsync())
                if (res.ResourceValue != "Pay at pickup") { res.ResourceValue = "Pay at pickup"; res.IsTouched = true; }
        }
        else await Set("ChitrioLocaleSettings.DemoPayAtPickup", false);
        await Set("PaymentSettings.ActivePaymentMethodSystemNames", string.Join(",", pay));
        log.Add("payments: " + string.Join(", ", pay));

        // ---- 7. units
        var weights = await _db.MeasureWeights.ToListAsync();
        var baseWeight = weights.FirstOrDefault(x => x.SystemKeyword == p.Units.Weight);
        if (baseWeight != null)
        {
            foreach (var w in weights) { var r = UnitMath.WeightRatio(w.SystemKeyword, p.Units.Weight); if (r.HasValue) w.Ratio = r.Value; }
            var first = p.Units.Weight == "lb" ? new[] { "lb", "oz" } : new[] { "kg", "g" };
            foreach (var w in weights) w.DisplayOrder = first.Contains(w.SystemKeyword) ? Array.IndexOf(first, w.SystemKeyword) : 10;
            await Set("MeasureSettings.BaseWeightId", baseWeight.Id);
        }
        var dims = await _db.MeasureDimensions.ToListAsync();
        var baseDim = dims.FirstOrDefault(x => x.SystemKeyword == p.Units.Length);
        if (baseDim != null)
        {
            foreach (var d in dims) { var r = UnitMath.LengthRatio(d.SystemKeyword, p.Units.Length); if (r.HasValue) d.Ratio = r.Value; }
            var first = p.Units.Length == "inch" ? new[] { "inch", "ft" } : new[] { "cm", "mm", "m" };
            foreach (var d in dims) d.DisplayOrder = first.Contains(d.SystemKeyword) ? Array.IndexOf(first, d.SystemKeyword) : 10;
            await Set("MeasureSettings.BaseDimensionId", baseDim.Id);
        }
        log.Add("units " + p.Units.Weight + " / " + p.Units.Length);

        // ---- 8. language, time zone, address form
        var offered = p.Locale.Offered.Select(x => x.Split('-')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mainCode = p.Locale.Default.Split('-')[0];
        var languages = await _db.Languages.OrderBy(x => x.Id).ToListAsync();
        var main = languages.FirstOrDefault(x => x.UniqueSeoCode.EqualsNoCase(mainCode));
        foreach (var l in languages)
        {
            if (l == main) { l.Published = true; l.LanguageCulture = p.Locale.Default; l.DisplayOrder = 0; l.FlagImageFileName = p.Country.ToLowerInvariant() + ".png"; }
            else if (!offered.Contains(l.UniqueSeoCode)) l.Published = false;
        }
        if (main != null)
        {
            await Set("LocalizationSettings.DefaultAdminLanguageId", main.Id);
        }
        await Set("LocalizationSettings.DetectBrowserUserLanguage", false);
        await Set("DateTimeSettings.DefaultStoreTimeZoneId", p.Time.DefaultTz);
        await Set("DateTimeSettings.AllowCustomersToSetTimeZone", false);
        await Set("AddressSettings.CountryEnabled", true);
        await Set("AddressSettings.StateProvinceEnabled", p.HasField("state"));
        await Set("AddressSettings.StateProvinceRequired", p.IsRequired("state"));
        await Set("AddressSettings.ZipPostalCodeEnabled", p.HasField("postal"));
        await Set("AddressSettings.ZipPostalCodeRequired", p.IsRequired("postal"));
        await Set("AddressSettings.StreetAddress2Enabled", p.HasField("line2"));
        await Set("AddressSettings.StreetAddress2Required", false);
        await Set("AddressSettings.PhoneEnabled", p.HasField("phone"));
        await Set("AddressSettings.PhoneRequired", p.Phone.Required || p.IsRequired("phone"));
        await Set("AddressSettings.ValidateEmailAddress", true);
        log.Add("language " + p.Locale.Default + ", time zone " + p.Time.DefaultTz);

        // ---- 9. order emails: Smartstore's own templates, owner + buyer, through the shop's own email account
        var shopName = (_storeContext.CurrentStore?.Name ?? "").Replace("(Demo)", "").Trim();
        var adminEmail = await _db.Customers.Where(x => !x.IsSystemAccount && !x.Deleted && x.Email != null && x.Email != "").OrderBy(x => x.Id).Select(x => x.Email).FirstOrDefaultAsync();
        var accountId = await _settings.GetSettingByKeyAsync<int>("EmailAccountSettings.DefaultEmailAccountId", 0, 0);
        var account = (accountId > 0 ? await _db.EmailAccounts.FindAsync(accountId) : null) ?? await _db.EmailAccounts.OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (account != null)
        {
            if (account.Email.EqualsNoCase("test@mail.com") && adminEmail.HasValue()) account.Email = adminEmail;
            if (account.DisplayName.IsEmpty() || account.DisplayName == "Store name") account.DisplayName = shopName;
            await Set("EmailAccountSettings.DefaultEmailAccountId", account.Id);
        }
        var templates = await _db.MessageTemplates.Where(x => x.Name == "OrderPlaced.StoreOwnerNotification" || x.Name == "OrderPlaced.CustomerNotification").ToListAsync();
        foreach (var t in templates) t.IsActive = true;
        if (await _settings.GetSettingByKeyAsync<string>("ContactDataSettings.ContactEmailAddress", null, 0) is null or "" && adminEmail.HasValue())
        {
            await Set("ContactDataSettings.ContactEmailAddress", adminEmail);
            await Set("ContactDataSettings.CompanyEmailAddress", adminEmail);
        }
        log.Add("order emails: " + templates.Count + " templates active");

        // ---- 10. legal page drafts
        var contact = (await _settings.GetSettingByKeyAsync<string>("ContactDataSettings.ContactEmailAddress", null, 0)).NullEmpty() ?? adminEmail ?? "";
        log.Add("legal pages: " + await SeedLegalAsync(p, shopName, contact, country.Name));

        // ---- 11. the contract settings other modules read
        await Set("ChitrioLocaleSettings.CountryCode", p.Country);
        await Set("ChitrioLocaleSettings.PackJson", p.Json);
        await Set("ChitrioLocaleSettings.PackVersion", p.Version);
        await Set("ChitrioLocaleSettings.AppliedOnUtc", DateTime.UtcNow.ToString("s") + "Z");
        await _db.SaveChangesAsync();

        _dbCache?.Clear();
        await _cache.ClearAsync();
        _logger.LogInformation("Chitrio.Locale: pack {Country} v{Version} applied ({Log})", p.Country, p.Version, string.Join("; ", log));
        return log;
    }

    public static string FlatRateKey(int shippingMethodId) => "ShippingRateComputationMethod.FixedRate.Rate.ShippingMethodId" + shippingMethodId;

    private async Task<int> SeedRate(int categoryId, int countryId, List<StateProvince> states, PackRate r, bool overwrite)
    {
        var stateId = 0;
        if (r.State != "*")
        {
            var st = states.FirstOrDefault(x => x.Abbreviation == r.State);
            if (st == null) return 0;
            stateId = st.Id;
        }
        if (!overwrite && (await _raw.TaxRowsAsync(countryId)).Any(x => x.StateProvinceId == stateId)) return 0;
        await _raw.SetTaxRateAsync(categoryId, countryId, stateId, r.Rate);
        return 1;
    }

    private async Task<string> ShopAddressLineAsync(string countryName)
    {
        var parts = new List<string>();
        foreach (var k in new[] { "Street", "Street2", "ZipCode", "City", "Region" })
        {
            var v = await _settings.GetSettingByKeyAsync<string>("CompanyInformationSettings." + k, null, 0);
            if (v.HasValue()) parts.Add(v.Trim());
        }
        if (parts.Count == 0)
        {
            var city = await _settings.GetSettingByKeyAsync<string>("ChitrioStoreSettings.City", null, 0);
            if (city.HasValue()) parts.Add(city.Trim());
        }
        return string.Join(", ", parts);
    }

    /// <summary>Writes Legal/&lt;cc&gt;/{terms,privacy,refund,shipping,payment}.html into the shop's pages. An owner's own text is never replaced.</summary>
    public async Task<string> SeedLegalAsync(CountryPack p, string shopName, string contactEmail, string countryName)
    {
        var dir = Path.Combine(LegalDir, (p.Legal.Templates.NullEmpty() ?? p.Key).ToLowerInvariant());
        var store = _storeContext.CurrentStore;
        var values = new Dictionary<string, string>
        {
            ["ShopName"] = shopName,
            ["ShopUrl"] = (store?.Url ?? "").TrimEnd('/'),
            ["ContactEmail"] = contactEmail,
            ["ShopEmail"] = contactEmail,
            ["ShopAddress"] = await ShopAddressLineAsync(countryName),
            ["ReturnDays"] = (p.Legal.ReturnDays > 0 ? p.Legal.ReturnDays : 14).ToString(),
            ["Country"] = countryName,
            ["Currency"] = p.Currency.Primary,
            ["Date"] = DateTime.UtcNow.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)
        };
        var done = new List<string>();
        var pages = p.Legal.Pages.Concat(new[] { "payment" }).Distinct();
        foreach (var page in pages)
        {
            if (!LegalTopics.TryGetValue(page, out var map)) continue;
            var file = Path.Combine(dir, page + ".html");
            if (!File.Exists(file)) continue;
            var raw = await File.ReadAllTextAsync(file);
            if (values["ShopAddress"].IsEmpty()) raw = raw.Replace("{{ShopAddress}}, ", "");
            var html = LegalText.Marker(p.Country) + LegalText.Fill(raw, values);
            var topic = await _db.Topics.FirstOrDefaultAsync(x => x.SystemName == map.System);
            var isNew = topic == null;
            if (isNew)
            {
                topic = new Topic { SystemName = map.System, IncludeInSitemap = true, IsPublished = true };
                _db.Topics.Add(topic);
            }
            else if (!LegalText.MayOverwrite(topic.Body)) { done.Add(page + " kept (owner text)"); continue; }
            topic.Title = map.Title; topic.Body = html; topic.IsPublished = true;
            await _db.SaveChangesAsync();
            if (isNew)
            {
                await _urlService.SaveSlugAsync(topic, map.Slug ?? map.System.ToLowerInvariant(), true);
                var menu = await _db.Menus.FirstOrDefaultAsync(x => x.SystemName == "FooterService");
                var model = "topic:" + map.System;
                if (menu != null && !await _db.MenuItems.AnyAsync(x => x.MenuId == menu.Id && x.Model == model))
                    _db.MenuItems.Add(new MenuItemEntity { MenuId = menu.Id, ProviderName = "entity", Model = model, Published = true, DisplayOrder = 4 });
                await _db.SaveChangesAsync();
            }
            done.Add(page);
        }
        return done.Count == 0 ? "no draft files in " + dir : string.Join(", ", done);
    }
}
