using Chitrio.Commerce.Core;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Configuration;
using Smartstore.Core.Localization;
using Smartstore.Engine.Modularity;
using Smartstore.Http;

namespace Chitrio.Commerce.Providers;

/// <summary>
/// Delivery charge by pincode: the shop's own delivery list, the shop's courier (Shiprocket live rate) or the all-India rate.
/// Shipping methods whose name contains "pick" (e.g. "Pick up at the shop") are free and always offered (if allowed).
/// A pincode the shop cannot reach gets no home delivery option and a clear message.
/// </summary>
[SystemName(SystemName)]
[FriendlyName("Delivery by pincode (own delivery + courier)")]
[Order(0)]
public class PincodeShippingProvider : IShippingRateComputationMethod, IConfigurable
{
    public const string SystemName = "Shipping.ChitrioPincode";
    /// <summary>Customer generic attribute: the last pincode the buyer checked (product/cart box).</summary>
    public const string SavedPinKey = "ChitrioPincode";

    private readonly IShippingService _shippingService;
    private readonly ISettingFactory _settingFactory;
    private readonly DeliveryService _delivery;
    private readonly Lazy<Smartstore.Core.Checkout.Orders.IOrderCalculationService> _calc;
    private readonly ChPack _pack;

    public PincodeShippingProvider(IShippingService shippingService, ISettingFactory settingFactory, DeliveryService delivery,
        Lazy<Smartstore.Core.Checkout.Orders.IOrderCalculationService> calc, ChPack pack)
    {
        _pack = pack;
        _shippingService = shippingService;
        _settingFactory = settingFactory;
        _delivery = delivery;
        _calc = calc;
    }

    public Localizer T { get; set; } = NullLocalizer.Instance;

    public RouteInfo GetConfigurationRoute() => new("Configure", "CommerceAdmin", new { area = "Admin" });

    public ShippingRateComputationMethodType ShippingRateComputationMethodType => ShippingRateComputationMethodType.Realtime;

    public IShipmentTracker ShipmentTracker => null;

    public static bool IsPickup(string methodName) => (methodName ?? "").ContainsNoCase("pick") || (methodName ?? "").Contains("पिक");

    public async Task<ShippingOptionResponse> GetShippingOptionsAsync(ShippingOptionRequest request)
    {
        var response = new ShippingOptionResponse();
        // Country gate: delivery by Indian pincode offers nothing outside India (the country pack's own shipping engine does).
        if (!(await _pack.GetAsync()).Pincode) return response;
        if (request.Items.IsNullOrEmpty())
        {
            response.Errors.Add(T("Admin.System.Warnings.NoShipmentItems"));
            return response;
        }

        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(request.StoreId);
        var methods = await _shippingService.GetAllShippingMethodsAsync(request.StoreId, request.MatchRules);
        var pin = request.ShippingAddress?.ZipPostalCode;
        // Cart estimate (no address yet): use the pincode the buyer already checked, so cart and checkout show the same fee.
        if (!pin.HasValue()) pin = request.Customer?.GenericAttributes.Get<string>(SavedPinKey);

        // Free delivery uses the real cart total (discounts, attributes, tax included), not list prices.
        var cart = new Smartstore.Core.Checkout.Cart.ShoppingCart(request.Customer, request.StoreId, request.Items);
        var (subtotal, weight) = await DeliveryService.CartTotalsAsync(_calc.Value, cart);

        DeliveryQuote quote = null;
        if (pin.HasValue()) quote = await _delivery.QuoteAsync(s, request.StoreId, pin, weight, subtotal);

        foreach (var m in methods)
        {
            var name = m.GetLocalized(x => x.Name);
            if (IsPickup(m.Name))
            {
                if (!s.AllowPickup) continue;
                response.ShippingOptions.Add(new ShippingOption { ShippingMethodId = m.Id, DisplayOrder = m.DisplayOrder, Name = name, Description = m.GetLocalized(x => x.Description), Rate = 0 });
                continue;
            }

            // No pincode yet (e.g. cart estimate without address): show the all-India rate as a guide.
            if (quote == null)
            {
                response.ShippingOptions.Add(new ShippingOption { ShippingMethodId = m.Id, DisplayOrder = m.DisplayOrder, Name = name, Description = T("Plugins.Chitrio.Commerce.Delivery.EnterPin").Value, Rate = s.AllIndiaFee });
                continue;
            }
            if (!quote.Serviceable) continue;

            var eta = quote.DaysMin == quote.DaysMax ? $"{quote.DaysMin}" : $"{quote.DaysMin}-{quote.DaysMax}";
            response.ShippingOptions.Add(new ShippingOption
            {
                ShippingMethodId = m.Id,
                DisplayOrder = m.DisplayOrder,
                Name = name,
                Description = quote.DaysMax <= 0 ? T("Plugins.Chitrio.Commerce.Delivery.Today").Value
                    : quote.DaysMax == 1 ? T("Plugins.Chitrio.Commerce.Delivery.Tomorrow").Value
                    : T("Plugins.Chitrio.Commerce.Delivery.OptionDesc", eta).ToString(),
                Rate = quote.Fee
            });
        }

        if (response.ShippingOptions.Count == 0)
        {
            response.Errors.Add(quote != null && !quote.Valid
                ? T("Plugins.Chitrio.Commerce.Delivery.BadPin").Value
                : T("Plugins.Chitrio.Commerce.Delivery.NotServed", quote?.Pincode ?? pin).ToString());
        }
        return response;
    }
}
