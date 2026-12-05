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

    public PaymentRulesFilter(ISettingFactory settingFactory, DeliveryService delivery)
    {
        _settingFactory = settingFactory;
        _delivery = delivery;
    }

    public async Task<bool> IsExcludedAsync(PaymentFilterRequest request)
    {
        var name = request.PaymentProvider?.Metadata?.SystemName;
        if (name != UpiQrProvider.SystemName && name != CodSystemName) return false;

        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(request.StoreId);
        if (name == UpiQrProvider.SystemName) return !s.UpiReady;

        if (!s.CodRulesEnabled || request.Cart == null || !request.Cart.HasItems) return false;

        decimal total = 0, weight = 0;
        foreach (var x in request.Cart.Items)
        {
            total += (x.Item.Product?.Price ?? 0) * x.Item.Quantity;
            weight += (x.Item.Product?.Weight ?? 0) * x.Item.Quantity;
        }

        DeliveryQuote quote = null;
        var pin = request.Cart.Customer?.ShippingAddress?.ZipPostalCode;
        if (pin.HasValue()) quote = await _delivery.QuoteAsync(s, request.StoreId, pin, weight, total);

        return CodRules.Check(total, s.CodMinOrderTotal, s.CodMaxOrderTotal, quote) != null;
    }
}
