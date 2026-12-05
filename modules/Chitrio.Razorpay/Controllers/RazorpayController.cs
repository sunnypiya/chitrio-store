using Chitrio.Razorpay.Models;
using Chitrio.Razorpay.Providers;
using Chitrio.Razorpay.Services;
using Chitrio.Razorpay.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Data;
using Smartstore.Web.Controllers;

namespace Chitrio.Razorpay.Controllers;

public class RazorpayController : PublicController
{
    private readonly SmartDbContext _db;
    private readonly IOrderProcessingService _orderProcessingService;
    private readonly RazorpayClient _client;

    public RazorpayController(SmartDbContext db, IOrderProcessingService orderProcessingService, RazorpayClient client)
    {
        _db = db;
        _orderProcessingService = orderProcessingService;
        _client = client;
    }

    private async Task<Order> FindOwnOrderAsync(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        var order = await _db.Orders.Include(x => x.BillingAddress).FirstOrDefaultAsync(x => x.OrderGuid == guid);
        if (order == null || order.Deleted || order.PaymentMethodSystemName != RazorpayProvider.SystemName) return null;
        if (order.CustomerId != Services.WorkContext.CurrentCustomer.Id) return null;
        return order;
    }

    [HttpGet, Route("razorpay/pay/{id}")]
    public async Task<IActionResult> Pay(string id)
    {
        var order = await FindOwnOrderAsync(id);
        if (order == null) return NotFound();
        if (order.PaymentStatus != PaymentStatus.Pending)
            return RedirectToAction("Details", "Order", new { id = order.Id });

        var s = await Services.SettingFactory.LoadSettingsAsync<RazorpaySettings>(order.StoreId);
        var model = new PayModel
        {
            OrderGuid = order.OrderGuid,
            OrderId = order.Id,
            OrderNumber = order.GetOrderNumber(),
            AmountPaise = RazorpayCore.ToPaise(order.OrderTotal),
            AmountFormatted = Services.CurrencyService.CreateMoney(order.OrderTotal, Services.CurrencyService.PrimaryCurrency).ToString(),
            BusinessName = s.BusinessName.NullEmpty() ?? Services.StoreContext.CurrentStore.Name,
            ThemeColor = s.ThemeColor.NullEmpty() ?? "#e3660b",
            KeyId = s.KeyId,
            PrefillName = order.BillingAddress?.GetFullName(),
            // Phone-only checkouts store a placeholder "...@noemail.invalid" address: never show it to the buyer.
            PrefillEmail = (order.BillingAddress?.Email ?? "").EndsWith(".invalid", StringComparison.OrdinalIgnoreCase) ? null : order.BillingAddress?.Email,
            PrefillPhone = order.BillingAddress?.PhoneNumber
        };

        if (!RazorpayClient.IsConfigured(s))
        {
            model.NotConfigured = true;
            return View(model);
        }

        if (Services.CurrencyService.PrimaryCurrency.CurrencyCode != "INR")
        {
            model.Error = T("Plugins.Chitrio.Razorpay.InrOnly");
            return View(model);
        }

        if (string.IsNullOrEmpty(order.AuthorizationTransactionCode) || !order.AuthorizationTransactionCode.StartsWith("order_"))
        {
            try
            {
                // Idempotent: one Razorpay order per shop order, reused on retry.
                order.AuthorizationTransactionCode = await _client.CreateOrderAsync(s, model.AmountPaise, model.OrderNumber, order.OrderGuid.ToString("N"));
                await _db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                model.Error = T("Plugins.Chitrio.Razorpay.CreateFailed");
                return View(model);
            }
        }

        model.RazorpayOrderId = order.AuthorizationTransactionCode;
        return View(model);
    }

    [HttpPost, Route("razorpay/verify"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Verify(string orderGuid, string razorpay_payment_id, string razorpay_order_id, string razorpay_signature)
    {
        var order = await FindOwnOrderAsync(orderGuid);
        if (order == null) return NotFound();

        var s = await Services.SettingFactory.LoadSettingsAsync<RazorpaySettings>(order.StoreId);
        var valid = order.AuthorizationTransactionCode == razorpay_order_id
            && RazorpayCore.VerifyPaymentSignature(razorpay_order_id, razorpay_payment_id, razorpay_signature, s.KeySecret);

        if (!valid)
        {
            _db.OrderNotes.Add(order, "Razorpay: payment signature check FAILED for payment " + razorpay_payment_id);
            await _db.SaveChangesAsync();
            NotifyError(T("Plugins.Chitrio.Razorpay.VerifyFailed"));
            return RedirectToAction(nameof(Pay), new { id = order.OrderGuid.ToString("N") });
        }

        if (order.PaymentStatus == PaymentStatus.Pending)
        {
            order.AuthorizationTransactionId = razorpay_payment_id;
            if (s.AutoCapture)
            {
                order.CaptureTransactionId = razorpay_payment_id;
                if (order.CanMarkOrderAsPaid()) await _orderProcessingService.MarkOrderAsPaidAsync(order);
            }
            else if (order.CanMarkOrderAsAuthorized())
            {
                await _orderProcessingService.MarkAsAuthorizedAsync(order);
            }
            _db.OrderNotes.Add(order, $"Razorpay: payment {razorpay_payment_id} verified (signature OK).");
            await _db.SaveChangesAsync();
        }

        return RedirectToAction("Completed", "Checkout");
    }
}
