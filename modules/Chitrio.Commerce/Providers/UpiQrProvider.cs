using Chitrio.Commerce.Settings;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Configuration;
using Smartstore.Core.Stores;
using Smartstore.Core.Widgets;
using Smartstore.Engine.Modularity;
using Smartstore.Http;

namespace Chitrio.Commerce.Providers;

/// <summary>
/// "Pay by UPI (scan QR)": works on day one with only the shop's UPI ID, no gateway KYC.
/// After the order the buyer sees a QR + "open UPI app" button for the exact amount, and can type the 12-digit UPI reference.
/// The order stays "pending" until the owner sees the money in their UPI app and presses "Mark as paid".
/// </summary>
[SystemName(SystemName)]
[FriendlyName("UPI QR (scan and pay)")]
[Order(1)]
[PaymentMethod(PaymentMethodType.Redirection)]
public class UpiQrProvider : PaymentMethodBase, IConfigurable
{
    public const string SystemName = "Payments.ChitrioUpiQr";

    private readonly IStoreContext _storeContext;
    private readonly ISettingFactory _settingFactory;

    public UpiQrProvider(IStoreContext storeContext, ISettingFactory settingFactory)
    {
        _storeContext = storeContext;
        _settingFactory = settingFactory;
    }

    public override bool RequiresPaymentSelection => false;

    public RouteInfo GetConfigurationRoute() => new("Configure", "CommerceAdmin", new { area = "Admin" });

    public override Widget GetPaymentInfoWidget()
        => new HtmlWidget($"<p class=\"mb-0\">{T("Plugins.Chitrio.Commerce.Upi.PaymentInfo")}</p>");

    public override async Task<(decimal FixedFeeOrPercentage, bool UsePercentage)> GetPaymentFeeInfoAsync(ShoppingCart cart)
    {
        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(_storeContext.CurrentStore.Id);
        return (s.UpiFee, false);
    }

    public override Task<ProcessPaymentResult> ProcessPaymentAsync(ProcessPaymentRequest request)
        => Task.FromResult(new ProcessPaymentResult { NewPaymentStatus = PaymentStatus.Pending });

    public override Task PostProcessPaymentAsync(PostProcessPaymentRequest request)
    {
        var store = _storeContext.GetStoreById(request.Order.StoreId) ?? _storeContext.CurrentStore;
        request.RedirectUrl = store.GetBaseUrl().TrimEnd('/') + "/upi/pay/" + request.Order.OrderGuid.ToString("N");
        return Task.CompletedTask;
    }

    public override Task<bool> CanRePostProcessPaymentAsync(Order order)
        => Task.FromResult(order != null && !order.Deleted && order.PaymentStatus == PaymentStatus.Pending && order.OrderStatus != OrderStatus.Cancelled);
}
