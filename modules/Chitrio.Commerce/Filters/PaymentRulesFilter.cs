using Chitrio.Commerce.Core;
using Chitrio.Commerce.Providers;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Configuration;

namespace Chitrio.Commerce.Filters;

/// <summary>
/// Hides payment methods that cannot work for this cart:
///  - UPI QR without a valid UPI ID ("add your UPI ID" state, buyers never see a broken option)
///  - Cash on Delivery over the shop's COD limit, under the minimum, or to a pincode where COD is not offered.
/// </summary>
public class PaymentRulesFilter : IPaymentMethodFilter
{
    public const string CodSystemName = "Payments.CashOnDelivery";

    private readonly ISettingFactory _settingFactory;
    private readonly DeliveryService _delivery;
    private readonly Lazy<Smartstore.Core.Checkout.Orders.IOrderCalculationService> _calc;

    private readonly Lazy<CodShieldService> _shield;
    private readonly Microsoft.AspNetCore.Http.IHttpContextAccessor _http;
    private readonly ChPack _pack;

    public PaymentRulesFilter(ISettingFactory settingFactory, DeliveryService delivery, Lazy<Smartstore.Core.Checkout.Orders.IOrderCalculationService> calc,
        Lazy<CodShieldService> shield, Microsoft.AspNetCore.Http.IHttpContextAccessor http, ChPack pack)
    {
        _pack = pack;
        _shield = shield;
        _http = http;
        _settingFactory = settingFactory;
        _delivery = delivery;
        _calc = calc;
    }

    public async Task<bool> IsExcludedAsync(PaymentFilterRequest request)
    {
        var name = request.PaymentProvider?.Metadata?.SystemName;
        if (name != UpiQrProvider.SystemName && name != CodSystemName) return false;

        // Country gate: UPI QR is India only; Cash on Delivery only where the country pack allows it.
        // The India COD rules below (rupee limit, pincode list, COD shield) run only with the COD shield feature.
        var gate = await _pack.GetAsync();
        if (name == UpiQrProvider.SystemName && !gate.Upi) return true;
        if (name == CodSystemName && !gate.CodAllowed) return true;
        if (name == CodSystemName && !gate.CodShield) return false;

        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(request.StoreId);
        if (name == UpiQrProvider.SystemName) return !s.UpiReady;

        if (!s.CodRulesEnabled || request.Cart == null || !request.Cart.HasItems) return false;

        // COD limit uses the real cart total (discounts, attributes, tax included).
        var (total, weight) = await DeliveryService.CartTotalsAsync(_calc.Value, request.Cart);

        DeliveryQuote quote = null;
        var pin = request.Cart.Customer?.ShippingAddress?.ZipPostalCode;
        if (pin.HasValue()) quote = await _delivery.QuoteAsync(s, request.StoreId, pin, weight, total);

        if (CodRules.Check(total, s.CodMinOrderTotal, s.CodMaxOrderTotal, quote) != null) return true;

        // COD shield, shop picked "no COD for high risk": hide COD for THIS order only (never for the buyer in general).
        if (s.CodShieldEnabled && s.CodShieldHighAction == CodRisk.ActBlock)
        {
            var items = _http.HttpContext?.Items;
            var probe = items?[CodShieldService.ProbeItemKey] as IDictionary<string, string>;
            const string cacheKey = "Chitrio.Cod.CartScore";
            var r = items?[cacheKey] as CodRiskResult;
            if (r == null)
            {
                r = await _shield.Value.ScoreCartAsync(request.Cart, s, total, probe);
                if (items != null && r != null) items[cacheKey] = r;
            }
            // Only when the shop can take online payment; otherwise the order goes on as COD and the buyer is asked to confirm.
            if (r?.Level == CodRisk.High && await _shield.Value.OnlineRouteAsync(s, request.StoreId) != null)
            {
                if (items != null) items[CodShieldService.BlockedItemKey] = r;
                return true;
            }
        }
        return false;
    }
}
