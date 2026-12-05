using System.Collections.Concurrent;
using System.Net.Http;
using Chitrio.Commerce.Core;
using Chitrio.Commerce.Settings;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Configuration;

namespace Chitrio.Commerce.Services;

/// <summary>
/// "Does the shop deliver to this pincode, how fast, for how much, is COD allowed?"
/// Self-delivery list, then the shop's Shiprocket account (if keys are set), then the all-India default.
/// Courier answers are cached for 6 hours per store + pincode + weight band + cod.
/// </summary>
public class DeliveryService
{
    public const string HttpClientName = "Shiprocket";
    static readonly ConcurrentDictionary<string, (CourierQuote Quote, DateTime Until)> Cache = new();

    private readonly ISettingFactory _settingFactory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger _logger;

    public DeliveryService(ISettingFactory settingFactory, IHttpClientFactory httpClientFactory, ILogger<DeliveryService> logger)
    {
        _settingFactory = settingFactory;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public ShiprocketApi CreateApi(CommerceSettings s)
        => new(_httpClientFactory.CreateClient(HttpClientName), s.ShiprocketEmail, s.ShiprocketPassword);

    public async Task<DeliveryQuote> QuoteAsync(int storeId, string pin, decimal weightKg = 0, decimal subtotal = 0)
    {
        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(storeId);
        return await QuoteAsync(s, storeId, pin, weightKg, subtotal);
    }

    public async Task<DeliveryQuote> QuoteAsync(CommerceSettings s, int storeId, string pin, decimal weightKg = 0, decimal subtotal = 0)
    {
        var d = s.ToDefaults();
        if (!Pincode.IsValid(pin)) return DeliveryPlanner.Plan(pin, d, null, subtotal);

        CourierQuote courier = null;
        // Only ask the courier when the pin is not on the self-delivery list.
        var self = PincodeRules.Find(PincodeRules.Parse(d.SelfDeliveryPincodes, out _), pin);
        if (self == null && s.ShiprocketReady)
        {
            courier = await CourierQuoteAsync(s, storeId, pin, weightKg <= 0 ? s.DefaultWeightKg : weightKg);
            if (courier != null && courier.Available && !s.ShiprocketLiveRates) courier.Rate = s.AllIndiaFee;
        }

        return DeliveryPlanner.Plan(pin, d, courier, subtotal);
    }

    async Task<CourierQuote> CourierQuoteAsync(CommerceSettings s, int storeId, string pin, decimal weightKg)
    {
        var band = Math.Ceiling(Math.Max(0.1m, weightKg) * 2) / 2; // 0.5 kg bands
        var key = $"{storeId}|{Pincode.Normalize(pin)}|{band}";
        if (Cache.TryGetValue(key, out var hit) && hit.Until > DateTime.UtcNow) return hit.Quote;
        try
        {
            var q = await CreateApi(s).ServiceabilityAsync(s.OriginPincode, pin, band, cod: true);
            if (!q.Available)
            {
                // cod=1 can hide prepaid-only couriers: ask once more for prepaid.
                q = await CreateApi(s).ServiceabilityAsync(s.OriginPincode, pin, band, cod: false);
                q.Cod = false;
            }
            Cache[key] = (q, DateTime.UtcNow.AddHours(6));
            if (Cache.Count > 5000) Cache.Clear();
            return q;
        }
        catch (Exception ex)
        {
            // Courier down or bad keys: fall back to the all-India default instead of blocking the sale.
            _logger.LogWarning(ex, "Shiprocket serviceability failed for {Pin}", pin);
            return null;
        }
    }

    public static void ClearCache() => Cache.Clear();

    /// <summary>
    /// The real cart total for COD limits and free delivery: line prices after attributes, tier prices and discounts, tax included.
    /// Falls back to list price x quantity if the calculation fails.
    /// </summary>
    public static async Task<(decimal Total, decimal WeightKg)> CartTotalsAsync(IOrderCalculationService calc, ShoppingCart cart)
    {
        decimal total = 0, weight = 0;
        if (cart == null || !cart.HasItems) return (0, 0);
        foreach (var x in cart.Items)
        {
            total += (x.Item.Product?.Price ?? 0) * x.Item.Quantity;
            weight += (x.Item.Product?.Weight ?? 0) * x.Item.Quantity;
        }
        if (calc != null)
        {
            try
            {
                var sub = await calc.GetShoppingCartSubtotalAsync(cart, includeTax: true);
                if (sub?.SubtotalWithDiscount.Amount > 0) total = sub.SubtotalWithDiscount.Amount;
            }
            catch
            {
                // keep the list-price estimate
            }
        }
        return (total, weight);
    }
}
