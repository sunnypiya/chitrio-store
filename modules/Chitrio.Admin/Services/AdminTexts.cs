using System.Text.RegularExpressions;
using Chitrio.Admin.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Localization;
using Smartstore.Engine.Initialization;

namespace Chitrio.Admin.Services;

/// <summary>
/// Admin wording: our name instead of the vendor name in the admin chrome, plain words on the dashboard cards, and Hindi
/// labels for the menu, dashboard and the most used buttons. Written once per <see cref="TextsVersion"/>.
/// Legal and licence texts are never touched.
/// </summary>
public class AdminTexts
{
    public const int TextsVersion = 4;

    private readonly SmartDbContext _db;
    private readonly ISettingService _settingService;
    private readonly ISettingFactory _settingFactory;

    /// <summary>English wording for shops outside India (no GST, no MRP). Same keys as in <see cref="Texts"/>.</summary>
    private static readonly Dictionary<string, string> AbroadEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Admin.Configuration.Settings.Tax"] = "Tax",
        ["Admin.Configuration.Tax"] = "Tax",
        ["Admin.Configuration.Tax.Categories"] = "Tax rates",
        ["Admin.Configuration.PriceLabels"] = "Price labels",
    };

    public AdminTexts(SmartDbContext db, ISettingService settingService, ISettingFactory settingFactory)
    {
        _db = db;
        _settingService = settingService;
        _settingFactory = settingFactory;
    }

    // key, English (null = keep), Hindi (null = keep)
    private static readonly (string Key, string En, string Hi)[] Texts =
    {
        // chrome
        ("Admin.PageTitle", "Chitrio Store admin", "Chitrio Store एडमिन"),
        ("Admin.Common.About", "About Chitrio Store", "Chitrio Store के बारे में"),
        ("Plugins.Chitrio.Admin.EasyMode", "Easy mode", "Easy mode"),
        ("Admin.Header.Logout", "Log out", "लॉग आउट"),
        ("Admin.Header.Account", "My account", "मेरा खाता"),
        ("Admin.Header.PublicStore", "Open my shop", "मेरी दुकान खोलें"),
        ("Admin.Header.ClearCache", null, "कैश साफ़ करें"),
        ("Admin.Common.Actions", null, "विकल्प"),
        ("Admin.Common.Stores", "My shop", "मेरी दुकान"),
        ("Admin.Help", null, "मदद"),

        // menu
        ("Admin.Dashboard", "Home", "होम"),
        ("Admin.Catalog", "Products", "प्रोडक्ट"),
        ("Admin.Catalog.Categories", "Categories", "कैटेगरी"),
        ("Admin.Catalog.Products.Manage", "All products", "सभी प्रोडक्ट"),
        ("Admin.Catalog.ProductReviews", "Reviews", "रिव्यू"),
        ("Admin.Catalog.Manufacturers", "Brands", "ब्रांड"),
        ("Admin.Catalog.ProductTags", "Tags", "टैग"),
        ("Admin.Catalog.LowStockReport", "Low stock", "कम स्टॉक"),
        ("Common.RecycleBin", null, "रीसायकल बिन"),
        ("Admin.Catalog.Attributes", "Options", "विकल्प"),
        ("Admin.Catalog.Attributes.ProductAttributes", "Product options (size, colour)", "प्रोडक्ट विकल्प (साइज़, रंग)"),
        ("Admin.Catalog.Attributes.SpecificationAttributes", "Product details for filters", "फ़िल्टर के लिए प्रोडक्ट जानकारी"),
        ("Admin.Sales", "Sales", "बिक्री"),
        ("Admin.Orders", "Orders", "ऑर्डर"),
        ("Admin.Orders.Shipments.List", "Deliveries", "डिलीवरी"),
        ("Admin.ReturnRequests", "Returns", "वापसी"),
        ("Admin.CurrentCarts", "Carts not yet ordered", "कार्ट जो अभी ऑर्डर नहीं हुए"),
        ("Admin.SalesReport.Bestsellers", "Best selling", "सबसे ज़्यादा बिकने वाले"),
        ("Admin.SalesReport.NeverSold", "Never sold", "कभी नहीं बिके"),
        ("Admin.Customers", "Customers", "ग्राहक"),
        ("Admin.Customers.Customers", "All customers", "सभी ग्राहक"),
        ("Admin.Customers.CustomerRoles", "Customer groups and staff", "ग्राहक समूह और स्टाफ़"),
        ("Admin.Customers.Reports", "Customer reports", "ग्राहक रिपोर्ट"),
        ("Admin.Configuration.ActivityLog.ActivityLog", "Activity log", "गतिविधि लॉग"),
        ("Admin.Promotions", "Offers", "ऑफ़र"),
        ("Admin.Promotions.Discounts", "Discounts and coupons", "छूट और कूपन"),
        ("Admin.ContentManagement", "Pages", "पेज"),
        ("Admin.ContentManagement.Topics", "Pages and policies", "पेज और नीतियाँ"),
        ("Admin.ContentManagement.Menus", "Menus", "मेन्यू"),
        ("Admin.ContentManagement.MessageTemplates", "Email texts", "ईमेल टेक्स्ट"),
        ("Admin.Configuration", "Settings", "सेटिंग"),
        ("Admin.Configuration.Settings", "Shop settings", "दुकान सेटिंग"),
        ("Admin.Configuration.Settings.GeneralCommon", "General", "सामान्य"),
        ("Admin.Configuration.Settings.Catalog", "Products and catalogue", "प्रोडक्ट और कैटलॉग"),
        ("Search.Title", null, "खोज"),
        ("Admin.Configuration.Settings.CustomerUser", "Customers and login", "ग्राहक और लॉगिन"),
        ("Admin.Configuration.Settings.ShoppingCart", "Cart", "कार्ट"),
        ("Admin.Configuration.Settings.Order", "Orders", "ऑर्डर"),
        ("Admin.Configuration.Payment", "Payments", "पेमेंट"),
        ("Admin.Configuration.Settings.Media", "Photos and files", "फ़ोटो और फ़ाइलें"),
        ("Admin.Configuration.Settings.Tax", "GST and tax", "GST और टैक्स"),
        ("Admin.Configuration.Settings.Shipping", "Delivery", "डिलीवरी"),
        ("Admin.Configuration.Settings.AllSettings", "All settings (advanced)", "सभी सेटिंग (एडवांस)"),
        ("Admin.Configuration.RegionalSettings", "Language, money, places", "भाषा, पैसा, जगह"),
        ("Admin.Configuration.Countries", "Countries and states", "देश और राज्य"),
        ("Admin.Configuration.Languages", "Languages", "भाषाएँ"),
        ("Admin.Configuration.Currencies", "Currency", "मुद्रा"),
        ("Admin.Configuration.Shipping", "Delivery", "डिलीवरी"),
        ("Admin.Configuration.Shipping.Methods", "Delivery options", "डिलीवरी विकल्प"),
        ("Admin.Configuration.Shipping.Providers", "Delivery charges", "डिलीवरी चार्ज"),
        ("Admin.Configuration.Tax", "GST", "GST"),
        ("Admin.Configuration.Tax.Categories", "GST rates", "GST दरें"),
        ("Admin.Configuration.Payment.Methods", "Payment options", "पेमेंट विकल्प"),
        ("Admin.Configuration.Lists", "Lists", "सूचियाँ"),
        ("Admin.Configuration.DeliveryTimes", "Delivery times", "डिलीवरी समय"),
        ("Admin.Configuration.QuantityUnit", "Units (kg, piece)", "इकाई (किलो, पीस)"),
        ("Admin.Configuration.Measures.Weights", "Weights", "वज़न"),
        ("Admin.Configuration.Measures.Dimensions", "Sizes", "माप"),
        ("Admin.Configuration.PriceLabels", "Price labels (MRP)", "कीमत लेबल (MRP)"),
        ("Admin.Configuration.EmailAccounts", "Email accounts", "ईमेल खाते"),
        ("Common.Import", null, "इम्पोर्ट"),
        ("Common.Export", null, "एक्सपोर्ट"),
        ("Admin.Configuration.Themes", "Shop look", "दुकान का रूप"),
        ("Admin.System", "System", "सिस्टम"),
        ("Admin.System.Log", "Error log", "एरर लॉग"),
        ("Admin.System.QueuedEmails", "Sent emails", "भेजे गए ईमेल"),
        ("Admin.System.ScheduleTasks", "Automatic tasks", "अपने आप चलने वाले काम"),
        ("Admin.System.Maintenance", "Maintenance", "रखरखाव"),
        ("Admin.System.Warnings", "Health check", "हेल्थ चेक"),
        ("Admin.System.SystemInfo", "System information", "सिस्टम जानकारी"),
        ("Admin.Plugins", "Add-ons", "ऐड-ऑन"),
        ("Admin.Plugins.Manage", "Manage add-ons", "ऐड-ऑन संभालें"),

        // dashboard cards in plain words
        ("Admin.Dashboard.StoreStatistics", "Your shop", "आपकी दुकान"),
        ("Admin.SalesReport.Incomplete", "Orders still open", "अधूरे ऑर्डर"),
        ("Admin.SalesReport.LatestOrders", "Newest orders", "नए ऑर्डर"),
        ("Admin.SalesReport.BestSellers", "Best selling products", "सबसे ज़्यादा बिकने वाले प्रोडक्ट"),
        ("Admin.SalesReport.TopCustomers", "Best customers", "सबसे अच्छे ग्राहक"),
        ("Admin.Report.CustomerRegistrations", "New customers", "नए ग्राहक"),
        ("Admin.Report.StoreStatistics", "Shop at a glance", "दुकान एक नज़र में"),
        ("Admin.Dashboard.PaymentMethods", "How customers pay", "ग्राहक कैसे पेमेंट करते हैं"),
        ("Admin.Dashboard.ContactRequests", "Messages from customers", "ग्राहकों के संदेश"),

        // dashboard, order list, order and product pages
        ("Admin.Report.Today", null, "आज"),
        ("Admin.Report.Yesterday", null, "कल"),
        ("Admin.Report.LastWeek", null, "पिछले 7 दिन"),
        ("Admin.Report.LastMonth", null, "पिछले 28 दिन"),
        ("Admin.Report.ThisYear", null, "इस साल"),
        ("Admin.Report.Registrations", "New sign-ups", "नए रजिस्ट्रेशन"),
        ("Admin.Dashboard.Customize", null, "डैशबोर्ड बदलें"),
        ("Admin.Customers.Reports.BestCustomers", "Best customers", "सबसे अच्छे ग्राहक"),
        ("Admin.Orders.Fields.OrderNumber", null, "ऑर्डर नंबर"),
        ("Admin.Orders.List.OrderNumber", null, "ऑर्डर नंबर"),
        ("Admin.Orders.List.OrderStatus", null, "ऑर्डर स्थिति"),
        ("Admin.Orders.Shipment", "Delivery", "डिलीवरी"),
        ("Admin.Orders.List.GoDirectlyToNumber", "Find order by number", "ऑर्डर नंबर से खोजें"),
        ("Admin.Orders.EditOrderDetails", "Order", "ऑर्डर"),
        ("Admin.Orders.BillingAndShipment", "Address and delivery", "पता और डिलीवरी"),
        ("Admin.Orders.Products", null, "प्रोडक्ट"),
        ("Admin.Orders.PdfInvoice", null, "ऑर्डर PDF"),
        ("Admin.Common.Print", null, "प्रिंट"),
        ("Admin.Common.General", null, "सामान्य"),
        ("Admin.Common.Preview", null, "देखें"),
        ("Admin.Catalog.Products.Fields.ProductType", null, "प्रोडक्ट का प्रकार"),
        ("Admin.Catalog.Products.Price", null, "कीमत"),
        ("Admin.Catalog.Products.Inventory", null, "स्टॉक"),
        ("Admin.Catalog.Products.Copy", null, "प्रोडक्ट कॉपी करें"),
        ("Admin.DataGrid.DisplayingItems", null, "{0}-{1}, कुल {2}"),
        ("Enums.OrderStatus.Pending", null, "नया"),
        ("Enums.OrderStatus.Processing", null, "तैयार हो रहा है"),
        ("Enums.OrderStatus.Complete", null, "पूरा"),
        ("Enums.OrderStatus.Cancelled", null, "रद्द"),
        ("Enums.PaymentStatus.Pending", null, "पेमेंट बाकी"),
        ("Enums.PaymentStatus.Paid", null, "पेमेंट मिला"),
        ("Common.ShowAll", null, "सब देखें"),
        // most used buttons and words
        ("Admin.Common.Save", null, "सेव करें"),
        ("Admin.Common.SaveContinue", null, "सेव करके जारी रखें"),
        ("Admin.Common.Delete", null, "हटाएँ"),
        ("Admin.Common.AddNew", "Add new", "नया जोड़ें"),
        ("Admin.Common.Edit", null, "बदलें"),
        ("Admin.Common.Search", null, "खोजें"),
        ("Admin.Common.BackToList", "Back to list", "सूची पर वापस"),
        ("Admin.Common.Cancel", null, "रद्द करें"),
        ("Common.Search", null, "खोजें"),
        ("Common.Back", null, "वापस"),
        ("Common.Close", null, "बंद करें"),
        ("Admin.Orders.Fields.OrderStatus", null, "ऑर्डर स्थिति"),
        ("Admin.Orders.Fields.PaymentStatus", null, "पेमेंट स्थिति"),
        ("Admin.Orders.Fields.ShippingStatus", null, "डिलीवरी स्थिति"),
        ("Admin.Orders.Fields.OrderTotal", null, "ऑर्डर कुल"),
        ("Admin.Orders.Fields.Customer", null, "ग्राहक"),
        ("Admin.Orders.Fields.CreatedOn", null, "तारीख"),
        ("Admin.Catalog.Products.Fields.Name", null, "प्रोडक्ट का नाम"),
        ("Admin.Catalog.Products.Fields.Price", null, "कीमत"),
        ("Admin.Catalog.Products.Fields.StockQuantity", null, "स्टॉक"),
        ("Admin.Catalog.Products.Fields.Published", null, "दुकान में दिखे"),
        ("Admin.Catalog.Products.Fields.ShortDescription", null, "छोटा विवरण"),
        ("Admin.Catalog.Products.Fields.FullDescription", null, "पूरा विवरण"),
        ("Admin.Catalog.Products.Pictures", null, "फ़ोटो"),
        ("Admin.Catalog.Products.Info", null, "जानकारी"),
    };

    // Vendor name in admin chrome texts -> our name. URLs, company names and licence notes are left alone.
    private static readonly Regex VendorWord = new(@"\bSmartstore(?![./\w])(?!\s+AG)", RegexOptions.Compiled);
    private static readonly string[] KeepKeys = { "Admin.Help.OtherWorkNote" };

    private static readonly HashSet<string> OurHindi = new(Texts.Where(x => x.Hi != null).Select(x => x.Hi));
    private static bool HasDevanagari(string s) => s.Any(c => c >= 'ऀ' && c <= 'ॿ');

    public async Task ApplyAsync(bool force)
    {
        var settings = await _settingFactory.LoadSettingsAsync<ChitrioAdminSettings>();
        // Country gate: the wording is written again when the shop's country changes (India: nothing changes).
        var gate = await new ChPack(_settingService).GetAsync();
        var sameCountry = string.Equals(settings.TextsCountry.NullEmpty() ?? "IN", gate.Country, StringComparison.OrdinalIgnoreCase);
        if (!force && settings.TextsVersion >= TextsVersion && sameCountry)
        {
            return;
        }

        var langs = await _db.Languages.AsNoTracking().Select(x => new { x.Id, x.UniqueSeoCode }).ToListAsync();
        var keys = Texts.Select(x => x.Key).Distinct().ToArray();
        var now = DateTime.UtcNow;

        foreach (var lang in langs)
        {
            var hi = string.Equals(lang.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
            var existing = await _db.LocaleStringResources.Where(x => x.LanguageId == lang.Id && keys.Contains(x.ResourceName)).ToListAsync();

            foreach (var t in Texts)
            {
                // Hindi language: Hindi text, or else our English plain words. Other languages: English plain words only.
                var value = hi ? (t.Hi ?? t.En) : t.En;
                if (!gate.IsIndia && !hi && AbroadEn.TryGetValue(t.Key, out var abroad)) value = abroad;
                if (value == null)
                {
                    continue;
                }

                var row = existing.FirstOrDefault(x => x.ResourceName.Equals(t.Key, StringComparison.OrdinalIgnoreCase));

                // Never overwrite a Hindi text someone already translated (storefront Hindi pack, owner edits).
                if (hi && t.Hi != null && row?.ResourceValue != null && HasDevanagari(row.ResourceValue) && !OurHindi.Contains(row.ResourceValue))
                {
                    continue;
                }
                if (row == null)
                {
                    row = new LocaleStringResource { LanguageId = lang.Id, ResourceName = t.Key, CreatedOnUtc = now };
                    _db.LocaleStringResources.Add(row);
                    existing.Add(row);
                }

                row.ResourceValue = value;
                row.IsTouched = true;
            }

            // Vendor name -> our name (admin texts only).
            var vendor = await _db.LocaleStringResources
                .Where(x => x.LanguageId == lang.Id && x.ResourceName.StartsWith("Admin.") && x.ResourceValue.Contains("Smartstore"))
                .ToListAsync();
            foreach (var r in vendor)
            {
                if (KeepKeys.Contains(r.ResourceName, StringComparer.OrdinalIgnoreCase) || r.ResourceValue.Contains("SmartStore AG"))
                {
                    continue;
                }

                var v = VendorWord.Replace(r.ResourceValue, "Chitrio Store");
                if (v != r.ResourceValue)
                {
                    r.ResourceValue = v;
                    r.IsTouched = true;
                }
            }

            await _db.SaveChangesAsync();
        }

        settings.TextsVersion = TextsVersion;
        await _settingService.ApplySettingAsync(settings, x => x.TextsVersion);
        if (!sameCountry)
        {
            settings.TextsCountry = gate.Country;
            await _settingService.ApplySettingAsync(settings, x => x.TextsCountry);
        }
        await _db.SaveChangesAsync();
    }
}

/// <summary>Writes new admin wording after a module update (runs once per <see cref="AdminTexts.TextsVersion"/>).</summary>
internal class AdminTextsInitializer : IApplicationInitializer
{
    private readonly AdminTexts _texts;

    public AdminTextsInitializer(AdminTexts texts) => _texts = texts;

    public int Order => 100;
    public bool ThrowOnError => false;
    public int MaxAttempts => 2;

    public Task InitializeAsync(HttpContext httpContext) => _texts.ApplyAsync(force: false);

    public Task OnFailAsync(Exception exception, bool willRetry) => Task.CompletedTask;
}
