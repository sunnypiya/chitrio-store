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

    /// <summary>Order key the COD shield (Chitrio.Commerce) stores its buyer link token under.</summary>
    const string CodTokenKey = "Chitrio.Cod.Token";

    /// <summary>Own order: the buyer's browser, or a COD shield link token (the WhatsApp link opens in another browser).</summary>
    private async Task<Order> FindOwnOrderAsync(string id, string t = null, bool codAdvance = false)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        var order = await _db.Orders.Include(x => x.BillingAddress).FirstOrDefaultAsync(x => x.OrderGuid == guid);
        if (order == null || order.Deleted) return null;
        if (order.PaymentMethodSystemName != (codAdvance ? "Payments.CashOnDelivery" : RazorpayProvider.SystemName)) return null;
        var token = order.GenericAttributes.Get<string>(CodTokenKey);
        bool byToken = !string.IsNullOrEmpty(t) && !string.IsNullOrEmpty(token) && RazorpayCore.FixedEquals(token, t);
        if (order.CustomerId != Services.WorkContext.CurrentCustomer.Id && !byToken) return null;
        if (codAdvance && !byToken) return null;
        return order;
    }

    [HttpGet, Route("razorpay/pay/{id}")]
    public async Task<IActionResult> Pay(string id, string t = null)
    {
        var order = await FindOwnOrderAsync(id, t);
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
            PrefillPhone = order.BillingAddress?.PhoneNumber,
            Token = t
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
    public async Task<IActionResult> Verify(string orderGuid, string razorpay_payment_id, string razorpay_order_id, string razorpay_signature, string t = null)
    {
        var order = await FindOwnOrderAsync(orderGuid, t);
        if (order == null) return NotFound();

        var s = await Services.SettingFactory.LoadSettingsAsync<RazorpaySettings>(order.StoreId);
        var valid = order.AuthorizationTransactionCode == razorpay_order_id
            && RazorpayCore.VerifyPaymentSignature(razorpay_order_id, razorpay_payment_id, razorpay_signature, s.KeySecret);

        if (!valid)
        {
            _db.OrderNotes.Add(order, "Razorpay: payment signature check FAILED for payment " + razorpay_payment_id);
            await _db.SaveChangesAsync();
            NotifyError(T("Plugins.Chitrio.Razorpay.VerifyFailed"));
            return RedirectToAction(nameof(Pay), new { id = order.OrderGuid.ToString("N"), t });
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

        if (order.CustomerId != Services.WorkContext.CurrentCustomer.Id && !string.IsNullOrEmpty(t))
            return Redirect(Url.Content($"~/cod/confirm/{order.OrderGuid:N}?t={Uri.EscapeDataString(t)}"));
        return RedirectToAction("Completed", "Checkout");
    }

    // ---------------------------------------------------------------- COD shield advance (the shop's own Razorpay)

    const string AdvanceDueKey = "Chitrio.Cod.AdvanceDue", AdvancePaidKey = "Chitrio.Cod.AdvancePaid", AdvanceRzpKey = "Chitrio.Cod.AdvanceRzpOrder";

    /// <summary>A risky COD order: the buyer pays a small advance to the shop's Razorpay, the rest stays cash on delivery.</summary>
    [HttpGet, Route("razorpay/advance/{id}")]
    public async Task<IActionResult> Advance(string id, string t)
    {
        var order = await FindOwnOrderAsync(id, t, codAdvance: true);
        if (order == null) return NotFound();
        var ga = order.GenericAttributes;
        var due = ga.Get<decimal>(AdvanceDueKey);
        var back = Url.Content($"~/cod/confirm/{order.OrderGuid:N}?t={Uri.EscapeDataString(t)}");
        if (due <= 0 || ga.Get<decimal>(AdvancePaidKey) > 0 || ga.Get<string>("Chitrio.Cod.State") != "awaiting") return Redirect(back);

        var s = await Services.SettingFactory.LoadSettingsAsync<RazorpaySettings>(order.StoreId);
        var model = new PayModel
        {
            OrderGuid = order.OrderGuid, OrderId = order.Id, OrderNumber = order.GetOrderNumber(),
            AmountPaise = RazorpayCore.ToPaise(due),
            AmountFormatted = Services.CurrencyService.CreateMoney(due, Services.CurrencyService.PrimaryCurrency).ToString(),
            BusinessName = s.BusinessName.NullEmpty() ?? Services.StoreContext.CurrentStore.Name,
            ThemeColor = s.ThemeColor.NullEmpty() ?? "#e3660b", KeyId = s.KeyId,
            PrefillName = order.BillingAddress?.GetFullName(), PrefillPhone = order.BillingAddress?.PhoneNumber,
            Token = t, VerifyUrl = "~/razorpay/advance/verify", BackUrl = back
        };
        if (!RazorpayClient.IsConfigured(s)) { model.NotConfigured = true; return View("Pay", model); }
        var rzp = ga.Get<string>(AdvanceRzpKey);
        if (string.IsNullOrEmpty(rzp))
        {
            try
            {
                rzp = await _client.CreateOrderAsync(s, model.AmountPaise, "ADV-" + model.OrderNumber, order.OrderGuid.ToString("N"));
                ga.Set(AdvanceRzpKey, rzp);
                await _db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
                model.Error = T("Plugins.Chitrio.Razorpay.CreateFailed");
                return View("Pay", model);
            }
        }
        model.RazorpayOrderId = rzp;
        return View("Pay", model);
    }

    [HttpPost, Route("razorpay/advance/verify"), ValidateAntiForgeryToken]
    public async Task<IActionResult> AdvanceVerify(string orderGuid, string razorpay_payment_id, string razorpay_order_id, string razorpay_signature, string t)
    {
        var order = await FindOwnOrderAsync(orderGuid, t, codAdvance: true);
        if (order == null) return NotFound();
        var ga = order.GenericAttributes;
        var s = await Services.SettingFactory.LoadSettingsAsync<RazorpaySettings>(order.StoreId);
        var valid = ga.Get<string>(AdvanceRzpKey) == razorpay_order_id
            && RazorpayCore.VerifyPaymentSignature(razorpay_order_id, razorpay_payment_id, razorpay_signature, s.KeySecret);
        if (!valid)
        {
            _db.OrderNotes.Add(order, "Razorpay: COD advance signature check FAILED for payment " + razorpay_payment_id);
            await _db.SaveChangesAsync();
            NotifyError(T("Plugins.Chitrio.Razorpay.VerifyFailed"));
            return RedirectToAction(nameof(Advance), new { id = orderGuid, t });
        }
        if (ga.Get<decimal>(AdvancePaidKey) <= 0)
        {
            var due = ga.Get<decimal>(AdvanceDueKey);
            ga.Set(AdvancePaidKey, due);
            ga.Set("Chitrio.Cod.State", "confirmed");
            ga.Set("Chitrio.Cod.DecidedUtc", DateTime.UtcNow.ToString("o"));
            ga.Set("Chitrio.Cod.AdvancePaymentId", razorpay_payment_id);
            _db.OrderNotes.Add(order, $"COD shield: advance {due:0.00} paid by Razorpay {razorpay_payment_id} (signature OK). Collect {order.OrderTotal - due:0.00} at delivery. Refunds of the advance go through your Razorpay dashboard.", false);
            await _db.SaveChangesAsync();
        }
        return Redirect(Url.Content($"~/cod/confirm/{order.OrderGuid:N}?t={Uri.EscapeDataString(t)}"));
    }
}
