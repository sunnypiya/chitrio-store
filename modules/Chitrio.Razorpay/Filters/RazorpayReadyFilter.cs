using Chitrio.Razorpay.Providers;
using Chitrio.Razorpay.Services;
using Chitrio.Razorpay.Settings;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Configuration;

namespace Chitrio.Razorpay.Filters;

/// <summary>
/// Buyers never see Razorpay until the shop has saved its own Key ID + Key Secret (and the store currency is INR).
/// Until then UPI QR and Cash on Delivery are the payment options.
/// </summary>
public class RazorpayReadyFilter : IPaymentMethodFilter
{
    private readonly ISettingFactory _settingFactory;
    private readonly ChPack _pack;
    public RazorpayReadyFilter(ISettingFactory settingFactory, ChPack pack) { _settingFactory = settingFactory; _pack = pack; }

    public async Task<bool> IsExcludedAsync(PaymentFilterRequest request)
    {
        if (request.PaymentProvider?.Metadata?.SystemName != RazorpayProvider.SystemName) return false;
        // Country gate: this gateway settles in INR only, so it is never offered outside India.
        if (!(await _pack.GetAsync()).Razorpay) return true;
        var s = await _settingFactory.LoadSettingsAsync<RazorpaySettings>(request.StoreId);
        return !RazorpayClient.IsConfigured(s);
    }
}
