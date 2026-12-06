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
        Services.GstInvoiceService gst, Services.CodShieldService shield, Services.ChPack pack, Smartstore.Scheduling.ITaskStore taskStore, ILogger<Events> logger)
    {
        var order = message.Order;
        var s = await settingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var gate = await pack.GetAsync();
        var baseUrl = (storeContext.GetStoreById(order.StoreId) ?? storeContext.CurrentStore).GetBaseUrl().TrimEnd('/');

        if (!gate.CodShield && order.PaymentMethodSystemName == PaymentRulesFilter.CodSystemName)
        {
            // Country pack without COD confirmation (e.g. UAE): a plain Cash on Delivery order, nothing to do.
        }
        else if (order.PaymentMethodSystemName == PaymentRulesFilter.CodSystemName && s.CodShieldEnabled)
        {
            // COD shield: score this order from the shop's own history; low = normal, medium/high = the shop's action.
            try
            {
                var token = CodRules.NewToken();
                await shield.ApplyAtPlacementAsync(order, s, $"{baseUrl}/cod/confirm/{order.OrderGuid:N}?t={token}", token);
                await db.SaveChangesAsync();
                await taskStore.GetOrAddTaskAsync<Tasks.CodShieldTask>(x =>
                {
                    x.Name = "Chitrio COD shield: reminders and time-outs";
                    x.CronExpression = "*/5 * * * *";
                    x.Enabled = true;
                });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "COD shield failed for order {OrderId}; the order goes on as a normal COD order.", order.Id);
            }
        }
        else if (order.PaymentMethodSystemName == PaymentRulesFilter.CodSystemName && s.CodConfirmRequired)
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
        else if (gate.Upi && order.PaymentMethodSystemName == UpiQrProvider.SystemName)
        {
            order.GenericAttributes.Set(UpiPayUrlKey, $"{baseUrl}/upi/pay/{order.OrderGuid:N}");
            db.OrderNotes.Add(order, "UPI QR order: check the money in your UPI app, then press Mark as paid.");
            await db.SaveChangesAsync();
        }

        // The bill number is issued now, so bills are numbered in order sequence (GST rule 46), not when first opened.
        if (!gate.Gst) return; // no GST bill outside India: the shop uses the normal order PDF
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
