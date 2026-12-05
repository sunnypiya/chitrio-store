using Chitrio.Commerce.Core;
using Chitrio.Commerce.Filters;
using Chitrio.Commerce.Providers;
using Chitrio.Commerce.Settings;
using Smartstore.Core.Checkout.Orders.Events;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Stores;
using Smartstore.Events;

namespace Chitrio.Commerce;

public class Events : IConsumer
{
    public const string CodStateKey = "Chitrio.Cod.State";      // awaiting | confirmed | declined
    public const string CodTokenKey = "Chitrio.Cod.Token";
    public const string CodConfirmUrlKey = "Chitrio.Cod.ConfirmUrl";
    public const string UpiPayUrlKey = "Chitrio.Upi.PayUrl";

    public async Task HandleEventAsync(OrderPlacedEvent message, SmartDbContext db, ISettingFactory settingFactory, IStoreContext storeContext,
        Services.GstInvoiceService gst, ILogger<Events> logger)
    {
        var order = message.Order;
        var s = await settingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var baseUrl = (storeContext.GetStoreById(order.StoreId) ?? storeContext.CurrentStore).GetBaseUrl().TrimEnd('/');

        if (order.PaymentMethodSystemName == PaymentRulesFilter.CodSystemName && s.CodConfirmRequired)
        {
            var token = CodRules.NewToken();
            var url = $"{baseUrl}/cod/confirm/{order.OrderGuid:N}?t={token}";
            order.GenericAttributes.Set(CodStateKey, "awaiting");
            order.GenericAttributes.Set(CodTokenKey, token);
            // Published for the WhatsApp alerts module: the buyer taps this link to confirm a COD order.
            order.GenericAttributes.Set(CodConfirmUrlKey, url);
            db.OrderNotes.Add(order, "COD order: waiting for confirmation (buyer link or owner call) before dispatch.");
            await db.SaveChangesAsync();
        }
        else if (order.PaymentMethodSystemName == UpiQrProvider.SystemName)
        {
            order.GenericAttributes.Set(UpiPayUrlKey, $"{baseUrl}/upi/pay/{order.OrderGuid:N}");
            db.OrderNotes.Add(order, "UPI QR order: check the money in your UPI app, then press Mark as paid.");
            await db.SaveChangesAsync();
        }

        // The bill number is issued now, so bills are numbered in order sequence (GST rule 46), not when first opened.
        try
        {
            await gst.IssueNumberAsync(order);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not issue bill number for order {OrderId}", order.Id);
        }
    }
}
