using Smartstore.Core.Checkout.Payment;

namespace Chitrio.Locale.Filters;

/// <summary>
/// A card or wallet gateway is active in a country pack from day one, but buyers only see it once the shop has saved
/// its OWN account keys. Until then it is simply not offered at checkout.
/// </summary>
public class GatewayReadyFilter : IPaymentMethodFilter
{
    private readonly ISettingService _settings;
    public GatewayReadyFilter(ISettingService settings) { _settings = settings; }

    public async Task<bool> IsExcludedAsync(PaymentFilterRequest request)
    {
        var name = request.PaymentProvider?.Metadata?.SystemName;
        if (name.IsEmpty()) return false;
        if (name == "Payments.StripeElements")
            return !await Has("StripeSettings.PublicApiKey", request.StoreId) || !await Has("StripeSettings.SecrectApiKey", request.StoreId);
        if (name.StartsWith("Payments.PayPal", StringComparison.OrdinalIgnoreCase))
            return !await Has("PayPalSettings.ClientId", request.StoreId) || !await Has("PayPalSettings.Secret", request.StoreId);
        return false;
    }

    private async Task<bool> Has(string key, int storeId)
        => (await _settings.GetSettingByKeyAsync<string>(key, null, storeId, true)).HasValue();
}
