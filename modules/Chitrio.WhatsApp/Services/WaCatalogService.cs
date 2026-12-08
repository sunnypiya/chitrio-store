using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using Chitrio.WhatsApp.Core;
using Chitrio.WhatsApp.Settings;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Pricing;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Common.Services;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Localization;
using Smartstore.Core.Seo;
using Smartstore.Core.Stores;
using Smartstore.Engine.Modularity;

namespace Chitrio.WhatsApp.Services;

/// <summary>
/// "Answer customer questions on WhatsApp from my catalogue": sends the shop's products and the facts the owner really
/// configured to Chitrio (POST /api/StoreWa/catalog). Chitrio answers buyers only from this, so nothing is guessed here.
/// Sent when the catalogue changed or every 6 hours; nothing is sent while the switch is off. No customer data.
/// </summary>
public class WaCatalogService
{
    /// <summary>The catalogue is looked at (built + compared) at most this often per shop; the task itself runs every minute.</summary>
    static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(10);
    static readonly ConcurrentDictionary<int, DateTime> NextCheck = new();

    private readonly SmartDbContext _db;
    private readonly ChitrioWaClient _client;
    private readonly ISettingService _settingService;
    private readonly IPriceCalculationService _priceCalc;
    private readonly ICurrencyService _currencyService;
    private readonly IPaymentService _paymentService;
    private readonly IUrlService _urlService;
    private readonly ILocalizedEntityService _localized;
    private readonly ModuleManager _moduleManager;
    private readonly ILogger<WaCatalogService> _logger;

    public WaCatalogService(SmartDbContext db, ChitrioWaClient client, ISettingService settingService, IPriceCalculationService priceCalc,
        ICurrencyService currencyService, IPaymentService paymentService, IUrlService urlService, ILocalizedEntityService localized,
        ModuleManager moduleManager, ILogger<WaCatalogService> logger)
    {
        _db = db;
        _client = client;
        _settingService = settingService;
        _priceCalc = priceCalc;
        _currencyService = currencyService;
        _paymentService = paymentService;
        _urlService = urlService;
        _localized = localized;
        _moduleManager = moduleManager;
        _logger = logger;
    }

    // ------------------------------------------------------------------ small state (one GenericAttributes row per store)

    /// <summary>
    /// KeyGroup "Store", EntityId = store id, Key = this, Value = "hash|pushed utc|hold-until utc" (round-trip dates).
    /// hash + pushed: the last body Chitrio took. hold-until: after a "not switched on for this shop" answer, the time
    /// before which Chitrio is not asked again.
    /// </summary>
    public const string StateKey = "ChitrioWa.Catalog";

    public sealed record State(string Hash, DateTime? PushedUtc, DateTime? HoldUntilUtc)
    {
        public static State Parse(string value)
        {
            var p = (value ?? "").Split('|');
            static DateTime? D(string v) => DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d.ToUniversalTime() : null;
            return new State(p[0].NullEmpty(), p.Length > 1 ? D(p[1]) : null, p.Length > 2 ? D(p[2]) : null);
        }

        public override string ToString() => $"{Hash}|{PushedUtc?.ToString("o")}|{HoldUntilUtc?.ToString("o")}";
    }

    private Task<Smartstore.Core.Common.GenericAttribute> StateRowAsync(int storeId, CancellationToken ct) =>
        _db.GenericAttributes.FirstOrDefaultAsync(g => g.KeyGroup == nameof(Store) && g.EntityId == storeId && g.Key == StateKey, ct);

    private async Task SaveStateAsync(int storeId, State state, CancellationToken ct)
    {
        var row = await StateRowAsync(storeId, ct);
        if (row == null)
        {
            row = new Smartstore.Core.Common.GenericAttribute { KeyGroup = nameof(Store), EntityId = storeId, Key = StateKey, StoreId = 0 };
            _db.GenericAttributes.Add(row);
        }
        row.Value = state.ToString();
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The owner changed the switch or the shop hours: look at the catalogue on the next run and ask Chitrio afresh
    /// (a "not switched on" wait is dropped). <paramref name="forgetLastPush"/>: switched off, so the next switch-on sends again.
    /// </summary>
    public async Task ResetAsync(int storeId, bool forgetLastPush, CancellationToken ct = default)
    {
        NextCheck.TryRemove(storeId, out _);
        var row = await StateRowAsync(storeId, ct);
        if (row == null) return;
        var st = State.Parse(row.Value);
        row.Value = (forgetLastPush ? new State(null, null, null) : st with { HoldUntilUtc = null }).ToString();
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// One step of the 1-minute task. Returns what happened: null (off / not due), "unchanged", "sent", "not-on"
    /// (Chitrio has the feature off for this shop: asked again in 6 hours), or "error: ...".
    /// </summary>
    public async Task<string> PushIfDueAsync(ChitrioWaSettings s, Store store, PackGate gate, bool now, CancellationToken ct)
    {
        if (!s.AiReplies) return null;
        var utc = DateTime.UtcNow;
        if (!now && NextCheck.TryGetValue(store.Id, out var next) && next > utc) return null;
        NextCheck[store.Id] = utc + CheckEvery;
        try
        {
            var st = State.Parse((await StateRowAsync(store.Id, ct))?.Value);
            if (st.HoldUntilUtc is DateTime hold && hold > utc) return "not-on";
            string json = await BuildJsonAsync(s, store, gate, ct);
            string hash = WaCatalog.Hash(json);
            if (!WaCatalog.ShouldPush(hash, st.Hash, st.PushedUtc, st.HoldUntilUtc, utc)) return "unchanged";

            var r = await _client.SendAsync(s, store.Id, HttpMethod.Post, "catalog", JsonNode.Parse(json), ct);
            if (r.Status == 404)
            {
                // Not switched on for this shop's Chitrio workspace: quiet, and not asked again for 6 hours.
                await SaveStateAsync(store.Id, st with { HoldUntilUtc = utc + WaCatalog.Repush }, ct);
                return "not-on";
            }
            if (!r.Ok) return "error: " + r.Error;

            await SaveStateAsync(store.Id, new State(hash, utc, null), ct);
            return "sent";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The catalogue must never stop the order alerts of the same run.
            _logger.LogWarning(ex, "Chitrio WhatsApp: the catalogue for AI replies could not be built.");
            return "error: " + ex.Message;
        }
    }

    /// <summary>The body exactly as it is sent (also shown by the admin preview).</summary>
    public async Task<string> BuildJsonAsync(ChitrioWaSettings s, Store store, PackGate gate, CancellationToken ct)
    {
        var primary = _currencyService.PrimaryCurrency;
        string currency = primary?.CurrencyCode.NullEmpty() ?? gate.Currency.NullEmpty() ?? "INR";
        string baseUrl = WaEventService.BaseUrl(store);

        var langs = await _db.Languages.AsNoTracking().Where(l => l.Published).OrderBy(l => l.DisplayOrder)
            .Select(l => new { l.Id, l.LanguageCulture, l.UniqueSeoCode }).ToListAsync(ct);
        string lang = gate.Hindi && langs.Count > 0 ? WaStage.Lang(langs[0].LanguageCulture) : "en";
        int hiId = gate.Hindi ? langs.Where(l => l.UniqueSeoCode == "hi").Select(l => l.Id).FirstOrDefault() : 0;

        var facts = await FactsAsync(s, store, gate, currency, ct);
        var products = await ProductsAsync(store, baseUrl, primary, currency, hiId, ct);
        return WaCatalog.Json(store.Name, baseUrl, lang, currency, facts, products);
    }

    // ------------------------------------------------------------------ products

    private async Task<List<WaCatalogProduct>> ProductsAsync(Store store, string baseUrl, Smartstore.Core.Common.Currency primary, string currency, int hiId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        // Published, visible, not deleted, simple products of this shop that have a price a buyer can be told.
        // Unfinished drafts of the Easy admin ("many photos") are not in the shop yet.
        var drafts = _db.GenericAttributes.Where(a => a.KeyGroup == nameof(Product) && a.Key == "ChitrioDraft" && a.Value == "1").Select(a => a.EntityId);
        var list = await _db.Products.AsNoTracking()
            .ApplyStandardFilter()
            .ApplyStoreFilter(store.Id)
            .Where(p => !p.Deleted && p.Visibility != ProductVisibility.Hidden && p.ProductTypeId == (int)ProductType.SimpleProduct
                && !p.CallForPrice && !p.CustomerEntersPrice && !drafts.Contains(p.Id)
                && (p.AvailableStartDateTimeUtc == null || p.AvailableStartDateTimeUtc <= now)
                && (p.AvailableEndDateTimeUtc == null || p.AvailableEndDateTimeUtc >= now))
            .OrderByDescending(p => p.UpdatedOnUtc).ThenByDescending(p => p.Id)
            .Take(WaCatalog.MaxProducts)
            .ToListAsync(ct);
        var result = new List<WaCatalogProduct>(list.Count);
        if (list.Count == 0) return result;
        var ids = list.Select(p => p.Id).ToArray();

        // Variants with their own stock (size / colour / weight): active ones only, as on the product page.
        var byAttr = list.Where(p => p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes).Select(p => p.Id).ToList();
        var combos = byAttr.Count == 0 ? new() : (await _db.ProductVariantAttributeCombinations.AsNoTracking()
                .Where(c => byAttr.Contains(c.ProductId) && c.IsActive)
                .Select(c => new { c.ProductId, c.StockQuantity, c.AllowOutOfStockOrders }).ToListAsync(ct))
            .GroupBy(c => c.ProductId).ToDictionary(g => g.Key, g => g.Select(c => (c.StockQuantity, c.AllowOutOfStockOrders)).ToList());

        // First category of each product (the one the shop lists it under first).
        var cats = (await _db.ProductCategories.AsNoTracking()
                .Where(pc => ids.Contains(pc.ProductId) && !pc.Category.Deleted && pc.Category.Published)
                .OrderBy(pc => pc.DisplayOrder).ThenBy(pc => pc.Id)
                .Select(pc => new { pc.ProductId, pc.Category.Name }).ToListAsync(ct))
            .GroupBy(x => x.ProductId).ToDictionary(g => g.Key, g => g.First().Name);

        var slugs = await _urlService.GetUrlRecordCollectionAsync(nameof(Product), new[] { 0 }, ids);
        var hiNames = hiId > 0 ? await _localized.GetLocalizedPropertyCollectionAsync(nameof(Product), ids) : null;

        // Prices as the shop shows them: the store's own price calculation (offers, discounts, tax display) in the primary currency.
        var options = _priceCalc.CreateDefaultOptions(true, null, primary);
        bool inr = string.Equals(currency, "INR", StringComparison.OrdinalIgnoreCase);
        string Show(Smartstore.Core.Common.Money m) => inr ? WaStage.Money(m.Amount, currency) : m.ToString();

        foreach (var p in list)
        {
            string price, oldPrice = null;
            try
            {
                var cp = await _priceCalc.CalculatePriceAsync(new PriceCalculationContext(p, options));
                // A product with priced variants (sizes, weights) shows its lowest price in the shop's lists: say "from".
                price = (cp.HasPriceRange ? "from " : "") + Show(cp.FinalPrice);
                if (cp.Saving.HasSaving && cp.Saving.SavingPrice.Amount > cp.FinalPrice.Amount) oldPrice = Show(cp.Saving.SavingPrice);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // No price we can stand behind: the product is left out (Chitrio then asks the owner).
                _logger.LogDebug(ex, "Chitrio WhatsApp catalogue: no price for product {ProductId}.", p.Id);
                continue;
            }

            var (inStock, stock) = WaCatalog.Stock(
                p.ManageInventoryMethod switch { ManageInventoryMethod.ManageStock => 1, ManageInventoryMethod.ManageStockByAttributes => 2, _ => 0 },
                p.StockQuantity, p.BackorderMode != BackorderMode.NoBackorders, p.DisableBuyButton,
                combos.TryGetValue(p.Id, out var cs) ? cs : null);

            string slug = slugs.GetSlug(0, p.Id);
            string nameHi = hiNames?.Find(hiId, p.Id, nameof(Product.Name))?.LocaleValue;
            result.Add(new WaCatalogProduct
            {
                Id = p.Id,
                Name = p.Name,
                NameHi = nameHi,
                Price = price,
                OldPrice = oldPrice,
                InStock = inStock,
                Stock = stock,
                Category = cats.TryGetValue(p.Id, out var cat) ? cat : null,
                Unit = p.BasePriceEnabled ? WaCatalog.Unit(p.BasePriceAmount, p.BasePriceMeasureUnit) : null,
                Url = slug.HasValue() ? $"{baseUrl}/{slug}/" : null,
                Short = p.ShortDescription.NullEmpty() ?? p.FullDescription,
            });
        }
        return result;
    }

    // ------------------------------------------------------------------ facts

    private Task<string> SettingAsync(string key, int storeId) => _settingService.GetSettingByKeyAsync<string>(key, null, storeId, true);

    static bool? Bool(string v) => bool.TryParse(v, out var b) ? b : null;
    static decimal? Dec(string v) => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    static int? Int(string v) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null;

    /// <summary>
    /// Only what the shop really configured. Other modules' settings are read by key (no project reference); a value that
    /// was never saved is left out instead of guessing the default.
    /// </summary>
    private async Task<List<KeyValuePair<string, string>>> FactsAsync(ChitrioWaSettings s, Store store, PackGate gate, string currency, CancellationToken ct)
    {
        var facts = new List<KeyValuePair<string, string>>();
        void Add(string key, string value) { if (value.HasValue()) facts.Add(new(key, value)); }
        int id = store.Id;
        string Money(decimal v) => WaStage.Money(v, currency);

        // The shop's open / closed switch (Easy admin "My shop", stock setting of the store).
        Add("open", Bool(await SettingAsync("StoreInformationSettings.StoreClosed", id)) == true ? "no" : "yes");
        Add("announcement", WaCatalog.Announcement((await SettingAsync("ChitrioStoreSettings.Announcement", id)).NullEmpty()
            ?? await SettingAsync("ChitrioStoreSettings.AnnouncementHi", id)));
        Add("hours", WaCatalog.Plain(s.ShopHours, 300));

        // Delivery: Chitrio Commerce (India pincode delivery). Only when that is the delivery method the checkout really
        // uses (active shipping method of the store) and its settings exist; any other shipping set-up is not described.
        bool pincodeDelivery = ((await SettingAsync("ShippingSettings.ActiveShippingRateComputationMethodSystemNames", id)) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains("Shipping.ChitrioPincode", StringComparer.OrdinalIgnoreCase);
        if (gate.Pincode && pincodeDelivery && (await SettingAsync("CommerceSettings.DeliverAllIndia", id)).HasValue())
        {
            bool courier = (await SettingAsync("CommerceSettings.ShiprocketEmail", id)).HasValue()
                && (await SettingAsync("CommerceSettings.ShiprocketPassword", id)).HasValue()
                && new string(((await SettingAsync("CommerceSettings.OriginPincode", id)) ?? "").Where(char.IsDigit).ToArray()).Length == 6;
            Add("delivery", WaCatalog.Delivery(new WaDeliveryFacts
            {
                SelfDeliveryPincodes = await SettingAsync("CommerceSettings.SelfDeliveryPincodes", id),
                SelfDeliveryFee = Dec(await SettingAsync("CommerceSettings.SelfDeliveryFee", id)),
                SelfDeliveryDays = Int(await SettingAsync("CommerceSettings.SelfDeliveryDays", id)),
                DeliverAllIndia = Bool(await SettingAsync("CommerceSettings.DeliverAllIndia", id)),
                AllIndiaFee = Dec(await SettingAsync("CommerceSettings.AllIndiaFee", id)),
                AllIndiaDaysMin = Int(await SettingAsync("CommerceSettings.AllIndiaDaysMin", id)),
                AllIndiaDaysMax = Int(await SettingAsync("CommerceSettings.AllIndiaDaysMax", id)),
                FreeDeliveryAbove = Dec(await SettingAsync("CommerceSettings.FreeDeliveryAbove", id)),
                Courier = courier,
                CourierLiveRates = courier && Bool(await SettingAsync("CommerceSettings.ShiprocketLiveRates", id)) == true,
                AllowPickup = Bool(await SettingAsync("CommerceSettings.AllowPickup", id)),
            }, Money));
        }

        // Payment methods that are on for this shop right now (the store's own list, with its own rules).
        try
        {
            var active = (await _paymentService.LoadActivePaymentProvidersAsync(null, id, null, false)).ToList();
            bool cod = active.Any(p => WaStage.IsCod(p.Metadata.SystemName));
            Add("cod", cod ? "yes" : "no");
            var names = active.Select(p => _moduleManager.GetLocalizedFriendlyName(p.Metadata).NullEmpty() ?? p.Metadata.FriendlyName)
                .Where(n => n.HasValue()).Select(n => n.Trim()).Distinct().ToList();
            if (names.Count > 0) Add("payment", string.Join(", ", names));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Chitrio WhatsApp catalogue: payment methods not read.");
        }

        // The shop's public phone: the store's contact number, else the number of the WhatsApp chat button.
        Add("contact", (await SettingAsync("ContactDataSettings.CompanyTelephoneNumber", id)).NullEmpty()
            ?? (await SettingAsync("ChitrioStoreSettings.WhatsAppNumber", id)).NullEmpty());

        // "returns": the store has no return-policy setting, so nothing is sent (Chitrio asks the owner).
        return facts;
    }
}
