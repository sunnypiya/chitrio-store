using System.IO;
using System.Text.Json;
using Chitrio.Commerce.Core;
using Chitrio.Commerce.Models;
using Chitrio.Commerce.Providers;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Imaging.Barcodes;
using Smartstore.Pdf;
using Smartstore.Web.Controllers;

namespace Chitrio.Commerce.Controllers;

public class CommerceController : PublicController
{
    private readonly SmartDbContext _db;
    private readonly DeliveryService _delivery;
    private readonly GstInvoiceService _gst;
    private readonly CourierService _courier;
    private readonly IBarcodeEncoder _barcode;
    private readonly IPdfConverter _pdf;
    private readonly IPaymentService _paymentService;

    public CommerceController(SmartDbContext db, DeliveryService delivery, GstInvoiceService gst, CourierService courier,
        IBarcodeEncoder barcode, IPdfConverter pdf, IPaymentService paymentService,
        Smartstore.Core.Checkout.Cart.IShoppingCartService cartService, Smartstore.Core.Checkout.Orders.IOrderCalculationService calc)
    {
        _cartService = cartService;
        _calc = calc;
        _db = db;
        _delivery = delivery;
        _gst = gst;
        _courier = courier;
        _barcode = barcode;
        _pdf = pdf;
        _paymentService = paymentService;
    }

    private readonly Smartstore.Core.Checkout.Cart.IShoppingCartService _cartService;
    private readonly Smartstore.Core.Checkout.Orders.IOrderCalculationService _calc;

    bool IsHindi => Services.WorkContext.WorkingLanguage?.UniqueSeoCode == "hi";

    // ------------------------------------------------------------------ pincode

    /// <summary>
    /// GET /chitrio/pincode/302001[?w=0.5&amp;sub=499] -> delivery answer for the product page, cart and checkout autofill.
    /// stateId = the store's StateProvince id for the guessed state (for address forms).
    /// </summary>
    [HttpGet, Route("chitrio/pincode/{pin}")]
    public async Task<IActionResult> Pincode(string pin, decimal w = 0, decimal sub = 0)
    {
        var storeId = Services.StoreContext.CurrentStore.Id;
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(storeId);
        // COD limit and free delivery follow the buyer's real cart total (not the list price, not a client value).
        var cart = await _cartService.GetCartAsync(Services.WorkContext.CurrentCustomer, Smartstore.Core.Checkout.Cart.ShoppingCartType.ShoppingCart, storeId);
        if (cart.HasItems)
        {
            var (cartTotal, cartWeight) = await DeliveryService.CartTotalsAsync(_calc, cart);
            sub = Math.Max(sub, cartTotal);
            if (w <= 0) w = cartWeight;
        }
        var q = await _delivery.QuoteAsync(s, storeId, pin, w, sub);
        string codBlock = q.Valid && q.Serviceable && q.Cod && s.CodRulesEnabled && sub > 0 ? CodRules.Check(sub, s.CodMinOrderTotal, s.CodMaxOrderTotal, null) : null;
        if (codBlock != null) q.Cod = false;
        int? stateId = null;
        if (q.StateAbbr.HasValue())
        {
            stateId = await _db.StateProvinces.Where(x => x.Country.TwoLetterIsoCode == "IN" && x.Abbreviation == q.StateAbbr)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync();
        }
        var ist = FinancialYear.ToIst(DateTime.UtcNow);
        var by = DeliveryPlanner.AddWorkingDays(ist, Math.Max(q.DaysMax, 0));
        var en = new System.Globalization.CultureInfo("en-IN");
        var hi = new System.Globalization.CultureInfo("hi-IN");
        var feeText = q.Fee == 0 ? "FREE" : Core.Money.Inr(q.Fee).Replace(".00", "");

        string msgEn, msgHi;
        if (!q.Valid) { msgEn = "Please enter a 6 digit pincode."; msgHi = "6 अंकों का पिनकोड डालें।"; }
        else if (!q.Serviceable) { msgEn = $"Sorry, we do not deliver to {q.Pincode} yet."; msgHi = $"माफ़ कीजिए, {q.Pincode} पर अभी डिलीवरी नहीं है।"; }
        else
        {
            var whenEn = q.DaysMax <= 1 ? (q.DaysMax == 0 ? "today" : "tomorrow") : "by " + by.ToString("ddd, d MMM", en);
            var whenHi = q.DaysMax <= 1 ? (q.DaysMax == 0 ? "आज" : "कल") : by.ToString("ddd, d MMM", hi) + " तक";
            string limitText = Core.Money.Inr(codBlock == "under-minimum" ? s.CodMinOrderTotal : s.CodMaxOrderTotal).Replace(".00", "");
            string codEn = q.Cod ? "Cash on Delivery available."
                : codBlock == "over-limit" ? $"Cash on Delivery is for orders up to {limitText}. Pay online for this order."
                : codBlock == "under-minimum" ? $"Cash on Delivery is for orders from {limitText}. Pay online for this order."
                : "Pay online for this pincode.";
            string codHi = q.Cod ? "कैश ऑन डिलीवरी उपलब्ध।"
                : codBlock == "over-limit" ? $"कैश ऑन डिलीवरी {limitText} तक के ऑर्डर पर है। इस ऑर्डर का भुगतान ऑनलाइन करें।"
                : codBlock == "under-minimum" ? $"कैश ऑन डिलीवरी {limitText} से ऊपर के ऑर्डर पर है। इस ऑर्डर का भुगतान ऑनलाइन करें।"
                : "इस पिनकोड पर ऑनलाइन भुगतान करें।";
            msgEn = $"Delivery to {q.Pincode} {whenEn}. {(q.Fee == 0 ? "Free delivery." : "Delivery " + feeText + ".")} {codEn}";
            msgHi = $"{q.Pincode} पर डिलीवरी {whenHi}। {(q.Fee == 0 ? "डिलीवरी फ्री।" : "डिलीवरी " + feeText + "।")} {codHi}";
        }

        return Json(new
        {
            pincode = q.Pincode, valid = q.Valid, serviceable = q.Serviceable, mode = q.Mode.ToString(),
            fee = q.Fee, feeText, daysMin = q.DaysMin, daysMax = q.DaysMax, byDate = by.ToString("yyyy-MM-dd"),
            cod = q.Cod, city = q.City, area = q.AreaName, state = q.StateAbbr, stateName = GstStates.NameFromCode(q.StateCode ?? ""), stateId,
            message = IsHindi ? msgHi : msgEn, messageEn = msgEn, messageHi = msgHi
        });
    }

    // ------------------------------------------------------------------ helpers

    async Task<Order> FindOwnOrderAsync(string id, string paymentSystemName = null)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        var order = await _db.Orders.Include(x => x.BillingAddress).FirstOrDefaultAsync(x => x.OrderGuid == guid);
        if (order == null || order.Deleted) return null;
        if (paymentSystemName != null && order.PaymentMethodSystemName != paymentSystemName) return null;
        if (order.CustomerId != Services.WorkContext.CurrentCustomer.Id) return null;
        return order;
    }

    // ------------------------------------------------------------------ UPI QR

    [HttpGet, Route("upi/pay/{id}")]
    public async Task<IActionResult> UpiPay(string id)
    {
        var order = await FindOwnOrderAsync(id, UpiQrProvider.SystemName);
        if (order == null) return NotFound();
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var model = new UpiPayModel
        {
            OrderGuid = order.OrderGuid.ToString("N"),
            OrderId = order.Id,
            OrderNumber = order.GetOrderNumber(),
            Amount = order.OrderTotal,
            AmountText = Core.Money.Inr(order.OrderTotal),
            Paid = order.PaymentStatus == PaymentStatus.Paid,
            Utr = order.GenericAttributes.Get<string>("Chitrio.Upi.Utr"),
            Hindi = IsHindi
        };
        if (!s.UpiReady) { model.NotConfigured = true; return View(model); }

        model.UpiId = s.UpiId.Trim();
        model.PayeeName = s.UpiPayeeName.NullEmpty() ?? Services.StoreContext.CurrentStore.Name;
        model.Link = Upi.PayLink(model.UpiId, model.PayeeName, order.OrderTotal, "Order " + model.OrderNumber);
        model.QrSvg = _barcode.EncodeBarcode(new BarcodePayload(model.Link, BarcodeType.Qr)).GenerateSvg(new BarcodeSvgOptions { Margin = 2 });
        return View(model);
    }

    [HttpPost, Route("upi/paid"), ValidateAntiForgeryToken]
    public async Task<IActionResult> UpiPaid(string orderGuid, string utr)
    {
        var order = await FindOwnOrderAsync(orderGuid, UpiQrProvider.SystemName);
        if (order == null) return NotFound();
        utr = (utr ?? "").Trim().Replace(" ", "");
        if (utr.HasValue() && !Upi.IsValidUtr(utr))
        {
            NotifyError(IsHindi ? "UPI रेफ़रेंस 12 अंकों का होता है।" : "The UPI reference has 12 digits.");
            return RedirectToAction(nameof(UpiPay), new { id = orderGuid });
        }
        if (order.PaymentStatus == PaymentStatus.Pending)
        {
            order.GenericAttributes.Set("Chitrio.Upi.BuyerSaysPaid", DateTime.UtcNow);
            if (utr.HasValue()) order.GenericAttributes.Set("Chitrio.Upi.Utr", utr);
            _db.OrderNotes.Add(order, "UPI: buyer says paid" + (utr.HasValue() ? ", UPI ref " + utr : "") + ". Check your UPI app, then Mark as paid.");
            await _db.SaveChangesAsync();
        }
        return RedirectToAction("Completed", "Checkout");
    }

    // ------------------------------------------------------------------ COD confirm (link sent by WhatsApp / shown to buyer)

    [HttpGet, Route("cod/confirm/{id}")]
    public async Task<IActionResult> CodConfirm(string id, string t)
    {
        var order = await FindByTokenAsync(id, t);
        if (order == null) return NotFound();
        return View(new CodConfirmModel
        {
            OrderGuid = order.OrderGuid.ToString("N"), Token = t, OrderNumber = order.GetOrderNumber(),
            AmountText = Core.Money.Inr(order.OrderTotal), State = order.GenericAttributes.Get<string>(Events.CodStateKey), Hindi = IsHindi,
            Cancelled = order.OrderStatus == OrderStatus.Cancelled
        });
    }

    /// <summary>POST only, so WhatsApp / link previews never confirm by themselves.</summary>
    [HttpPost, Route("cod/confirm"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CodConfirmPost(string orderGuid, string t, string answer)
    {
        var order = await FindByTokenAsync(orderGuid, t);
        if (order == null) return NotFound();
        var state = order.GenericAttributes.Get<string>(Events.CodStateKey);
        if (state == "awaiting" && order.OrderStatus != OrderStatus.Cancelled)
        {
            var yes = answer != "no";
            order.GenericAttributes.Set(Events.CodStateKey, yes ? "confirmed" : "declined");
            _db.OrderNotes.Add(order, yes ? "COD order confirmed by the buyer (link)." : "Buyer said NO to this COD order (link). Please cancel it.");
            await _db.SaveChangesAsync();
        }
        return RedirectToAction(nameof(CodConfirm), new { id = orderGuid, t });
    }

    async Task<Order> FindByTokenAsync(string id, string t)
    {
        if (!Guid.TryParse(id, out var guid) || t.IsEmpty()) return null;
        var order = await _db.Orders.FirstOrDefaultAsync(x => x.OrderGuid == guid && !x.Deleted);
        var token = order?.GenericAttributes.Get<string>(Events.CodTokenKey);
        return token.HasValue() && RazorFree.FixedEquals(token, t) ? order : null;
    }

    // ------------------------------------------------------------------ GST invoice for the buyer

    [HttpGet, Route("gst-invoice/{id}")]
    public async Task<IActionResult> Invoice(string id, bool html = false)
    {
        if (!Guid.TryParse(id, out var guid)) return NotFound();
        var order = await _gst.LoadOrderAsync(guid: guid);
        if (order == null || order.CustomerId != Services.WorkContext.CurrentCustomer.Id) return NotFound();
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        if (!s.BuyerCanDownloadInvoice) return NotFound();
        return await RenderInvoiceAsync(order, html);
    }

    async Task<IActionResult> RenderInvoiceAsync(Order order, bool html)
    {
        var model = await _gst.BuildAsync(order, await InvoiceHelper.PaymentNameAsync(HttpContext.RequestServices.GetService(typeof(Smartstore.Engine.Modularity.ModuleManager)) as Smartstore.Engine.Modularity.ModuleManager, _paymentService, order), Services.StoreContext.CurrentStore.Name);
        var page = await InvokeViewAsync("GstInvoice", model);
        return await InvoiceHelper.ToResultAsync(this, _pdf, model, page, html);
    }

    // ------------------------------------------------------------------ Shiprocket tracking webhook

    /// <summary>Shiprocket panel: Settings > API > Webhooks, URL = {store}/courier/webhook (Shiprocket refuses URLs containing its own name), token = the one shown in our settings.</summary>
    [HttpPost, Route("courier/webhook"), WebhookEndpoint, IgnoreAntiforgeryToken]
    public async Task<IActionResult> ShiprocketWebhook()
    {
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(Services.StoreContext.CurrentStore.Id);
        var token = Request.Headers["x-api-key"].ToString();
        if (s.ShiprocketWebhookToken.IsEmpty() || !RazorFree.FixedEquals(s.ShiprocketWebhookToken, token)) return Unauthorized();

        string body;
        using (var reader = new StreamReader(Request.Body)) body = await reader.ReadToEndAsync();
        string awb = null, status = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            awb = r.TryGetProperty("awb", out var a) ? (a.ValueKind == JsonValueKind.String ? a.GetString() : a.GetRawText()) : null;
            status = r.TryGetProperty("current_status", out var st) ? st.GetString() : (r.TryGetProperty("shipment_status", out var ss) ? ss.GetString() : null);
        }
        catch { return BadRequest(); }
        if (awb.IsEmpty()) return Ok();

        var attr = await _db.GenericAttributes.FirstOrDefaultAsync(x => x.KeyGroup == "Order" && x.Key == CourierService.AwbKey && x.Value == awb);
        if (attr == null) return Ok();
        var order = await _db.Orders.FirstOrDefaultAsync(x => x.Id == attr.EntityId);
        if (order != null) await _courier.RefreshAsync(order, status);
        return Ok();
    }
}

public static class InvoiceHelper
{
    public static async Task<string> PaymentNameAsync(Smartstore.Engine.Modularity.ModuleManager moduleManager, IPaymentService paymentService, Order order)
    {
        var pm = await paymentService.LoadPaymentProviderBySystemNameAsync(order.PaymentMethodSystemName);
        if (pm == null || moduleManager == null) return order.PaymentMethodSystemName;
        return moduleManager.GetLocalizedFriendlyName(pm.Metadata);
    }

    public static async Task<IActionResult> ToResultAsync(Controller c, IPdfConverter pdf, GstInvoiceModel model, string page, bool html)
    {
        if (html) return c.Content(page, "text/html");
        var stream = await pdf.GeneratePdfAsync(new PdfConversionSettings
        {
            Size = PdfPageSize.A4,
            Margins = new PdfPageMargins { Top = 10, Bottom = 10, Left = 10, Right = 10 },
            Page = pdf.CreateHtmlInput(page)
        });
        if (stream == null) return c.Content(page, "text/html");
        return c.File(stream, "application/pdf", model.Number.Replace("/", "-") + ".pdf");
    }
}

static class RazorFree
{
    public static bool FixedEquals(string a, string b)
    {
        var x = System.Text.Encoding.UTF8.GetBytes(a ?? "");
        var y = System.Text.Encoding.UTF8.GetBytes(b ?? "");
        return x.Length == y.Length && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(x, y);
    }
}
