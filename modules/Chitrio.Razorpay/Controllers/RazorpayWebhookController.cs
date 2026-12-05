using System.IO;
using Chitrio.Razorpay.Providers;
using Chitrio.Razorpay.Services;
using Chitrio.Razorpay.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Web.Controllers;

namespace Chitrio.Razorpay.Controllers;

public class RazorpayWebhookController : SmartController
{
    const string EventIdsKey = "Razorpay.EventIds";
    private readonly SmartDbContext _db;
    private readonly IOrderProcessingService _orderProcessingService;

    public RazorpayWebhookController(SmartDbContext db, IOrderProcessingService orderProcessingService)
    {
        _db = db;
        _orderProcessingService = orderProcessingService;
    }

    [HttpPost, Route("razorpay/webhook"), WebhookEndpoint, IgnoreAntiforgeryToken]
    public async Task<IActionResult> Webhook()
    {
        string body;
        using (var reader = new StreamReader(Request.Body, leaveOpen: true))
            body = await reader.ReadToEndAsync();

        RazorpayEvent evt;
        try { evt = RazorpayCore.ParseWebhook(body); }
        catch { return BadRequest(); }

        // Locate order (ids are untrusted until the signature is checked with that store's secret).
        Order order = null;
        if (evt.OrderId.HasValue())
            order = await _db.Orders.FirstOrDefaultAsync(x => x.PaymentMethodSystemName == RazorpayProvider.SystemName && x.AuthorizationTransactionCode == evt.OrderId);
        if (order == null && evt.PaymentId.HasValue())
            order = await _db.Orders.FirstOrDefaultAsync(x => x.PaymentMethodSystemName == RazorpayProvider.SystemName && x.AuthorizationTransactionId == evt.PaymentId);

        var storeId = order?.StoreId ?? Services.StoreContext.CurrentStore.Id;
        var s = await Services.SettingFactory.LoadSettingsAsync<RazorpaySettings>(storeId);
        if (!RazorpayCore.VerifyWebhookSignature(body, Request.Headers["X-Razorpay-Signature"], s.WebhookSecret))
        {
            Logger.Warn("Razorpay webhook: invalid signature.");
            return BadRequest();
        }

        if (order == null)
        {
            Logger.Warn("Razorpay webhook {0}: no matching order ({1}/{2}).", evt.Event, evt.OrderId, evt.PaymentId);
            return Ok();
        }

        // Repeat deliveries: skip event ids we already processed.
        var eventId = Request.Headers["X-Razorpay-Event-Id"].ToString();
        var seen = order.GenericAttributes.Get<List<string>>(EventIdsKey) ?? new List<string>();
        if (eventId.HasValue() && seen.Contains(eventId)) return Ok();

        var refundIds = order.GenericAttributes.Get<List<string>>(RazorpayProvider.RefundIdsKey) ?? new List<string>();
        var snapshot = new OrderSnapshot
        {
            TotalPaise = RazorpayCore.ToPaise(order.OrderTotal),
            RefundedPaise = RazorpayCore.ToPaise(order.RefundedAmount),
            IsPaidOrRefunded = order.PaymentStatus is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded,
            IsAuthorized = order.PaymentStatus == PaymentStatus.Authorized,
            KnownRefundIds = new HashSet<string>(refundIds)
        };

        var d = RazorpayCore.Decide(evt, snapshot);
        switch (d.Action)
        {
            case WebhookAction.MarkPaid:
                if (order.AuthorizationTransactionId.IsEmpty()) order.AuthorizationTransactionId = evt.PaymentId;
                order.CaptureTransactionId = evt.PaymentId;
                if (order.CanMarkOrderAsPaid()) await _orderProcessingService.MarkOrderAsPaidAsync(order);
                _db.OrderNotes.Add(order, $"Razorpay webhook {evt.Event}: payment {evt.PaymentId} captured.");
                break;
            case WebhookAction.MarkAuthorized:
                if (order.AuthorizationTransactionId.IsEmpty()) order.AuthorizationTransactionId = evt.PaymentId;
                if (order.CanMarkOrderAsAuthorized()) await _orderProcessingService.MarkAsAuthorizedAsync(order);
                _db.OrderNotes.Add(order, $"Razorpay webhook: payment {evt.PaymentId} authorized.");
                break;
            case WebhookAction.NoteFailure:
                _db.OrderNotes.Add(order, $"Razorpay webhook: payment {evt.PaymentId} failed. {d.Reason}");
                break;
            case WebhookAction.RefundFull:
            case WebhookAction.RefundPartial:
                refundIds.Add(evt.RefundId);
                order.GenericAttributes.Set(RazorpayProvider.RefundIdsKey, refundIds);
                if (d.Action == WebhookAction.RefundFull && order.CanRefundOffline())
                    await _orderProcessingService.RefundOfflineAsync(order);
                else if (order.CanPartiallyRefundOffline(RazorpayCore.FromPaise(d.AmountPaise)))
                    await _orderProcessingService.PartiallyRefundOfflineAsync(order, RazorpayCore.FromPaise(d.AmountPaise));
                _db.OrderNotes.Add(order, $"Razorpay webhook: refund {evt.RefundId} of {RazorpayCore.FromPaise(d.AmountPaise):0.00} INR recorded.");
                break;
            case WebhookAction.AmountMismatch:
                _db.OrderNotes.Add(order, "Razorpay webhook: AMOUNT MISMATCH, order not marked paid. " + d.Reason);
                break;
        }

        if (eventId.HasValue())
        {
            seen.Add(eventId);
            order.GenericAttributes.Set(EventIdsKey, seen.TakeLast(25).ToList());
        }
        await _db.SaveChangesAsync();
        return Ok();
    }
}
