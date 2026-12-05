using Chitrio.Razorpay.Services;
using Chitrio.Razorpay.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Stores;
using Smartstore.Core.Widgets;
using Smartstore.Engine.Modularity;
using Smartstore.Http;

namespace Chitrio.Razorpay.Providers;

[SystemName("Payments.Razorpay")]
[FriendlyName("Razorpay")]
[Order(0)]
[PaymentMethod(PaymentMethodType.Redirection)]
public class RazorpayProvider : PaymentMethodBase, IConfigurable
{
    public const string SystemName = "Payments.Razorpay";
    public const string RefundIdsKey = "Razorpay.RefundIds";

    private readonly SmartDbContext _db;
    private readonly IStoreContext _storeContext;
    private readonly ISettingFactory _settingFactory;
    private readonly RazorpayClient _client;

    public RazorpayProvider(SmartDbContext db, IStoreContext storeContext, ISettingFactory settingFactory, RazorpayClient client)
    {
        _db = db;
        _storeContext = storeContext;
        _settingFactory = settingFactory;
        _client = client;
    }

    public ILogger Logger { get; set; } = NullLogger.Instance;

    public override bool SupportCapture => true;
    public override bool SupportRefund => true;
    public override bool SupportPartiallyRefund => true;

    public RouteInfo GetConfigurationRoute() => new("Configure", "RazorpayAdmin", new { area = "Admin" });

    public override Widget GetPaymentInfoWidget()
        => new HtmlWidget($"<p class=\"mb-0\">{T("Plugins.Chitrio.Razorpay.PaymentInfo")}</p>");

    public override async Task<(decimal FixedFeeOrPercentage, bool UsePercentage)> GetPaymentFeeInfoAsync(ShoppingCart cart)
    {
        var s = await _settingFactory.LoadSettingsAsync<RazorpaySettings>(_storeContext.CurrentStore.Id);
        return (s.AdditionalFee, s.AdditionalFeePercentage);
    }

    public override Task<ProcessPaymentResult> ProcessPaymentAsync(ProcessPaymentRequest request)
        => Task.FromResult(new ProcessPaymentResult { NewPaymentStatus = PaymentStatus.Pending });

    public override Task PostProcessPaymentAsync(PostProcessPaymentRequest request)
    {
        var store = _storeContext.GetStoreById(request.Order.StoreId) ?? _storeContext.CurrentStore;
        request.RedirectUrl = store.GetBaseUrl().TrimEnd('/') + "/razorpay/pay/" + request.Order.OrderGuid.ToString("N");
        return Task.CompletedTask;
    }

    public override Task<bool> CanRePostProcessPaymentAsync(Order order)
        => Task.FromResult(order != null && !order.Deleted && order.PaymentStatus == PaymentStatus.Pending
            && order.OrderStatus != OrderStatus.Cancelled);

    public override async Task<CapturePaymentResult> CaptureAsync(CapturePaymentRequest request)
    {
        var order = request.Order;
        var s = await _settingFactory.LoadSettingsAsync<RazorpaySettings>(order.StoreId);
        var result = new CapturePaymentResult { NewPaymentStatus = order.PaymentStatus };
        var status = await _client.CaptureAsync(s, order.AuthorizationTransactionId, RazorpayCore.ToPaise(order.OrderTotal));
        result.CaptureTransactionId = order.AuthorizationTransactionId;
        result.CaptureTransactionResult = status;
        result.NewPaymentStatus = PaymentStatus.Paid;
        return result;
    }

    public override async Task<RefundPaymentResult> RefundAsync(RefundPaymentRequest request)
    {
        var order = request.Order;
        var s = await _settingFactory.LoadSettingsAsync<RazorpaySettings>(order.StoreId);
        long? amount = request.IsPartialRefund ? RazorpayCore.ToPaise(request.AmountToRefund.Amount) : null;
        var refundId = await _client.RefundAsync(s, order.AuthorizationTransactionId, amount);

        // Remember the refund so the refund.processed webhook does not apply it twice.
        var ids = order.GenericAttributes.Get<List<string>>(RefundIdsKey) ?? new List<string>();
        if (!ids.Contains(refundId)) ids.Add(refundId);
        order.GenericAttributes.Set(RefundIdsKey, ids);
        await _db.SaveChangesAsync();

        return new RefundPaymentResult
        {
            NewPaymentStatus = request.IsPartialRefund ? PaymentStatus.PartiallyRefunded : PaymentStatus.Refunded
        };
    }
}
