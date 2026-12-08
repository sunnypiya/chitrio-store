using System.IO;
using System.Text.Json;
using Chitrio.Commerce.Core;
using Chitrio.Commerce.Models;
using Chitrio.Commerce.Providers;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

    /// <summary>Country gate for this request (India shops: everything on).</summary>
    Task<PackGate> GateAsync() => HttpContext.RequestServices.GetRequiredService<ChPack>().GetAsync();

    // ------------------------------------------------------------------ pincode

    /// <summary>
    /// GET /chitrio/pincode/302001[?w=0.5&amp;sub=499] -> delivery answer for the product page, cart and checkout autofill.
    /// stateId = the store's StateProvince id for the guessed state (for address forms).
    /// </summary>
    [HttpGet, Route("chitrio/pincode/{pin}")]
    public async Task<IActionResult> Pincode(string pin, decimal w = 0, decimal sub = 0)
    {
        if (!(await GateAsync()).Pincode) return NotFound();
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
        // Remember the pincode on the buyer's own session so the cart estimate uses the same delivery fee as checkout.
        var me = Services.WorkContext.CurrentCustomer;
        if (q.Valid && me != null && !me.IsSystemAccount && me.GenericAttributes.Get<string>(PincodeShippingProvider.SavedPinKey) != q.Pincode)
        {
            me.GenericAttributes.Set(PincodeShippingProvider.SavedPinKey, q.Pincode);
            await _db.SaveChangesAsync();
        }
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

    async Task<Order> FindOwnOrderAsync(string id, string paymentSystemName = null, string t = null)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        var order = await _db.Orders.Include(x => x.BillingAddress).FirstOrDefaultAsync(x => x.OrderGuid == guid);
        if (order == null || order.Deleted) return null;
        if (paymentSystemName != null && order.PaymentMethodSystemName != paymentSystemName) return null;
        // The buyer's own browser, or the COD shield link (WhatsApp opens it in another browser) after a switch to online pay.
        var token = order.GenericAttributes.Get<string>(Events.CodTokenKey);
        bool byToken = t.HasValue() && token.HasValue() && RazorFree.FixedEquals(token, t);
        if (order.CustomerId != Services.WorkContext.CurrentCustomer.Id && !byToken) return null;
        return order;
    }

    // ------------------------------------------------------------------ UPI QR

    [HttpGet, Route("upi/pay/{id}")]
    public async Task<IActionResult> UpiPay(string id, string t = null)
    {
        if (!(await GateAsync()).Upi) return NotFound();
        var order = await FindOwnOrderAsync(id, UpiQrProvider.SystemName, t);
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
    public async Task<IActionResult> UpiPaid(string orderGuid, string utr, string t = null)
    {
        if (!(await GateAsync()).Upi) return NotFound();
        var order = await FindOwnOrderAsync(orderGuid, UpiQrProvider.SystemName, t);
        if (order == null) return NotFound();
        utr = (utr ?? "").Trim().Replace(" ", "");
        if (utr.HasValue() && !Upi.IsValidUtr(utr))
        {
            NotifyError(IsHindi ? "UPI रेफ़रेंस 12 अंकों का होता है।" : "The UPI reference has 12 digits.");
            return RedirectToAction(nameof(UpiPay), new { id = orderGuid, t });
        }
        if (order.PaymentStatus == PaymentStatus.Pending)
        {
            order.GenericAttributes.Set("Chitrio.Upi.BuyerSaysPaid", DateTime.UtcNow);
            if (utr.HasValue()) order.GenericAttributes.Set("Chitrio.Upi.Utr", utr);
            _db.OrderNotes.Add(order, "UPI: buyer says paid" + (utr.HasValue() ? ", UPI ref " + utr : "") + ". Check your UPI app, then Mark as paid.");
            await _db.SaveChangesAsync();
        }
        if (order.CustomerId != Services.WorkContext.CurrentCustomer.Id) return RedirectToAction(nameof(UpiPay), new { id = orderGuid, t });
        return RedirectToAction("Completed", "Checkout");
    }

    // ------------------------------------------------------------------ COD confirm (link sent by WhatsApp / shown to buyer)

    [HttpGet, Route("cod/confirm/{id}")]
    public async Task<IActionResult> CodConfirm(string id, string t, string a = null)
    {
        if (!(await GateAsync()).CodShield) return NotFound();
        var order = await FindByTokenAsync(id, t);
        if (order == null) return NotFound();
        var ga = order.GenericAttributes;
        var model = new CodConfirmModel
        {
            OrderGuid = order.OrderGuid.ToString("N"), Token = t, OrderNumber = order.GetOrderNumber(),
            AmountText = Core.Money.Inr(order.OrderTotal), State = ga.Get<string>(Events.CodStateKey), Hindi = IsHindi,
            Cancelled = order.OrderStatus == OrderStatus.Cancelled,
            ShieldAction = ga.Get<string>(CodShieldService.ActionKey), Pick = a is "yes" or "no" ? a : null,
        };
        if (DateTime.TryParse(ga.Get<string>(CodShieldService.DueKey), null, System.Globalization.DateTimeStyles.RoundtripKind, out var due))
            model.DueText = due.AddMinutes(330).ToString(IsHindi ? "d MMM, h:mm tt" : "d MMM, h:mm tt", new System.Globalization.CultureInfo("en-IN"));
        var g = model.OrderGuid; var te = Uri.EscapeDataString(t);
        if (model.State == "prepay")
            model.PayUrl = order.PaymentMethodSystemName == CodShieldService.RazorpaySystemName ? $"~/razorpay/pay/{g}?t={te}" : $"~/upi/pay/{g}?t={te}";
        else if (model.ShieldAction == CodRisk.ActPrepaid)
        {
            var off = ga.Get<decimal>(CodShieldService.PrepaidOffKey);
            model.PrepaidOffText = Core.Money.Inr(off).Replace(".00", "");
            model.PrepaidTotalText = Core.Money.Inr(Math.Max(1, order.OrderTotal - off - order.PaymentMethodAdditionalFeeInclTax));
        }
        else if (model.ShieldAction == CodRisk.ActAdvance)
        {
            var adv = ga.Get<decimal>(CodShieldService.AdvanceKey);
            model.AdvanceText = Core.Money.Inr(adv).Replace(".00", "");
            model.CollectText = Core.Money.Inr(order.OrderTotal - adv);
            model.AdvanceSent = model.State == "advance-check";
            var shield = HttpContext.RequestServices.GetService(typeof(CodShieldService)) as CodShieldService;
            model.PayUrl = await shield.RazorpayReadyAsync(order.StoreId) ? $"~/razorpay/advance/{g}?t={te}" : $"~/cod/advance/{g}?t={te}";
        }
        return View(model);
    }

    /// <summary>POST only, so WhatsApp / link previews never confirm by themselves.</summary>
    [HttpPost, Route("cod/confirm"), ValidateAntiForgeryToken]
    public async Task<IActionResult> CodConfirmPost(string orderGuid, string t, string answer)
    {
        if (!(await GateAsync()).CodShield) return NotFound();
        var order = await FindByTokenAsync(orderGuid, t);
        if (order == null) return NotFound();
        var ga = order.GenericAttributes;
        var state = ga.Get<string>(Events.CodStateKey);
        var action = ga.Get<string>(CodShieldService.ActionKey);
        if (state == "awaiting" && order.OrderStatus != OrderStatus.Cancelled && answer == "prepay" && action == CodRisk.ActPrepaid)
        {
            var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
            var shield = HttpContext.RequestServices.GetService(typeof(CodShieldService)) as CodShieldService;
            var route = await shield.SwitchToPrepaidAsync(order, s);
            var g = order.OrderGuid.ToString("N"); var te = Uri.EscapeDataString(t);
            if (route == "razorpay") return Redirect(Url.Content($"~/razorpay/pay/{g}?t={te}"));
            if (route == "upi") return Redirect(Url.Content($"~/upi/pay/{g}?t={te}"));
        }
        else
        {
            // yes / no. With the advance action a yes changes nothing: the page shows the pay button (COD only after the advance).
            await ApplyCodAnswerAsync(order, answer, CodAnswer.ViaLink);
        }
        return RedirectToAction(nameof(CodConfirm), new { id = orderGuid, t });
    }

    // Wrong-token tries on the answer endpoint: 8 per order in 10 minutes, then 429 for that order (no token guessing).
    // Per order and not per caller address: all real calls come from Chitrio's one address, and nobody else may slow those down.
    static readonly FailBrake AnswerOrderBrake = new(8, TimeSpan.FromMinutes(10));

    /// <summary>
    /// POST /cod/answer/{order guid}?t={token}, answer = yes | no (form field, or JSON {"answer":"yes"}).
    /// Server to server: the buyer replied 1 (confirm) or 2 (cancel) to the shop's WhatsApp COD question and Chitrio passes
    /// the answer on. Same gate, same per-order token and same rule as the buyer's confirm page. Always answers JSON.
    /// </summary>
    [HttpPost, Route("cod/answer/{id}"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> CodAnswerPost(string id, string t, string answer = null)
    {
        static JsonResult Out(int status, object body) => new(body) { StatusCode = status };
        if (!(await GateAsync()).CodShield) return Out(404, new { ok = false });

        var now = DateTime.UtcNow;
        string orderKey = Guid.TryParse(id, out var orderGuid) ? orderGuid.ToString("N") : null;
        if (orderKey == null) return Out(404, new { ok = false });
        if (AnswerOrderBrake.Blocked(orderKey, now)) return Out(429, new { ok = false, reason = "slow-down" });

        var order = await FindByTokenAsync(id, t);
        if (order == null)
        {
            AnswerOrderBrake.Fail(orderKey, now);
            return Out(404, new { ok = false });
        }

        if (answer.IsEmpty() && (Request.ContentType ?? "").Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var doc = await JsonDocument.ParseAsync(Request.Body, default, HttpContext.RequestAborted);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String)
                    answer = a.GetString();
            }
            catch (JsonException) { }
        }

        var step = await ApplyCodAnswerAsync(order, answer, CodAnswer.ViaWhatsApp);
        string state = CodAnswer.StateOrNone(order.GenericAttributes.Get<string>(Events.CodStateKey));
        string number = order.GetOrderNumber();
        bool cancelled = order.OrderStatus == OrderStatus.Cancelled;
        return step switch
        {
            CodAnswer.Step.BadAnswer => Out(400, new { ok = false, state, reason = "bad-answer" }),
            CodAnswer.Step.AdvanceRequired => Out(409, new { ok = false, state, reason = "advance-required" }),
            CodAnswer.Step.NotWaiting => Out(200, new { ok = true, state, changed = false, order = number, cancelled }),
            _ => Out(200, new { ok = true, state, changed = true, order = number, cancelled }),
        };
    }

    /// <summary>
    /// The one place where a buyer's yes / no changes a waiting COD order (confirm page and WhatsApp reply).
    /// yes: confirmed. no: declined, and with the COD shield on a still pending order is cancelled.
    /// Nothing changes when the order does not wait any more, or when a yes needs the advance payment first.
    /// </summary>
    async Task<CodAnswer.Step> ApplyCodAnswerAsync(Order order, string answer, string via)
    {
        var ga = order.GenericAttributes;
        var action = ga.Get<string>(CodShieldService.ActionKey);
        var step = CodAnswer.Decide(ga.Get<string>(Events.CodStateKey), order.OrderStatus == OrderStatus.Cancelled, action, answer);
        if (step is not (CodAnswer.Step.Confirm or CodAnswer.Step.Decline)) return step;

        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var yes = step == CodAnswer.Step.Confirm;
        ga.Set(Events.CodStateKey, yes ? "confirmed" : "declined");
        if (action.HasValue()) ga.Set(CodShieldService.DecidedKey, DateTime.UtcNow.ToString("o"));
        _db.OrderNotes.Add(order, CodAnswer.Note(yes, via, !s.CodShieldEnabled));
        await _db.SaveChangesAsync();
        if (!yes && s.CodShieldEnabled && order.OrderStatus == OrderStatus.Pending)
        {
            var orders = HttpContext.RequestServices.GetService(typeof(IOrderProcessingService)) as IOrderProcessingService;
            await orders.CancelOrderAsync(order, false);
            _db.OrderNotes.Add(order, "COD shield: cancelled because the buyer said no.", false);
            await _db.SaveChangesAsync();
        }
        return step;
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
        if (!(await GateAsync()).Gst) return NotFound();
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
        if (!(await GateAsync()).Shiprocket) return NotFound();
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
