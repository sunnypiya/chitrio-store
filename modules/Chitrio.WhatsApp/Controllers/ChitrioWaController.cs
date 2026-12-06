using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text;
using Chitrio.WhatsApp.Services;
using Chitrio.WhatsApp.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Web.Controllers;

namespace Chitrio.WhatsApp.Controllers;

/// <summary>
/// The pages behind the WhatsApp buttons. No login: each link is signed by the store (WaLinks) and expires.
///   /chitrio/wa/o/{id}   owner: the order + ONE next-step button (Accept, Packed, Shipped, Delivered)
///   /chitrio/wa/t/{id}   buyer: where is my order (read only)
///   /chitrio/wa/c/{id}   buyer: back to the cart (guest carts are restored on this phone)
///   /chitrio/wa/optin    the checkout box
/// GET never changes anything (link previews and double taps are safe); the owner presses a button to act.
/// </summary>
public class ChitrioWaController : PublicController
{
    private readonly SmartDbContext _db;
    private readonly ChitrioWaSettings _settings;
    private readonly IOrderProcessingService _orders;
    private readonly ICustomerService _customers;

    public ChitrioWaController(SmartDbContext db, ChitrioWaSettings settings, IOrderProcessingService orders, ICustomerService customers)
    {
        _db = db;
        _settings = settings;
        _orders = orders;
        _customers = customers;
    }

    private bool Valid(string kind, int id, long e, string s) => WaLinks.Verify(_settings.LinkSecret, kind, id, e, s, DateTime.UtcNow);

    private Task<Order> LoadAsync(int id) => _db.Orders
        .Include(x => x.OrderItems).ThenInclude(x => x.Product)
        .Include(x => x.BillingAddress).Include(x => x.ShippingAddress).Include(x => x.Shipments)
        .FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);

    // ------------------------------------------------------------------------------------------ owner --

    [HttpGet("chitrio/wa/o/{id:int}")]
    public async Task<IActionResult> Owner(int id, long e, string s, string a, string msg)
    {
        if (!Valid(WaLinks.Owner, id, e, s)) return Page(T2("यह लिंक पुराना हो गया है. Admin में ऑर्डर खोलें.", "This link has expired. Open the order in your admin."), null, 410);
        var o = await LoadAsync(id);
        if (o == null) return Page(T2("ऑर्डर नहीं मिला.", "Order not found."), null, 404);
        return Page(null, OwnerBody(o, e, s, msg, a));
    }

    [HttpPost("chitrio/wa/o/{id:int}"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> OwnerAct(int id, long e, string s, string step, string courier, string tracking)
    {
        if (!Valid(WaLinks.Owner, id, e, s)) return Page(T2("यह लिंक पुराना हो गया है.", "This link has expired."), null, 410);
        var o = await LoadAsync(id);
        if (o == null) return Page(T2("ऑर्डर नहीं मिला.", "Order not found."), null, 404);
        bool packed = o.GenericAttributes.Get<string>(WaStage.GaPacked).HasValue();
        string next = WaStage.NextStep(o.OrderStatus, o.ShippingStatus, packed);
        string done;
        // Only the step the page offered (or cancel before shipping): a stale tab cannot skip or repeat a step.
        if (step == "codok" && WaCod.Hold(o))
        {
            o.GenericAttributes.Set(WaCod.StateKey, "confirmed");
            o.GenericAttributes.Set("Chitrio.Cod.DecidedUtc", DateTime.UtcNow.ToString("o"));
            _db.OrderNotes.Add(o, "COD shield: owner confirmed with the buyer (from WhatsApp).", false);
            done = "codok";
        }
        else if (step == next && next == WaStage.StepAccept && WaCod.Hold(o))
        {
            return Redirect(Self(id, e, s, "stale"));
        }
        else if (step == "cancel" && next is WaStage.StepAccept or WaStage.StepPack or WaStage.StepShip)
        {
            await _orders.CancelOrderAsync(o, false);
            _db.OrderNotes.Add(o, "Cancelled from WhatsApp.");
            done = "cancel";
        }
        else if (step != next || next == WaStage.StepDone)
        {
            return Redirect(Self(id, e, s, "stale"));
        }
        else if (next == WaStage.StepAccept)
        {
            o.OrderStatus = OrderStatus.Processing;
            _db.OrderNotes.Add(o, "Accepted from WhatsApp.");
            done = next;
        }
        else if (next == WaStage.StepPack)
        {
            o.GenericAttributes.Set(WaStage.GaPacked, DateTime.UtcNow.ToString("o"));
            _db.OrderNotes.Add(o, "Packed (marked from WhatsApp).");
            done = next;
        }
        else if (next == WaStage.StepShip)
        {
            string tr = (tracking ?? "").Trim().Truncate(80), cr = (courier ?? "").Trim().Truncate(60);
            var shipment = await _orders.AddShipmentAsync(o, cr, tr, null, null);
            if (shipment != null)
            {
                await _db.SaveChangesAsync();
                if (cr.HasValue()) { shipment.GenericAttributes.Set("ChitrioShip.Carrier", cr); }
                await _orders.ShipAsync(shipment, false);
            }
            else o.ShippingStatus = ShippingStatus.Shipped;
            _db.OrderNotes.Add(o, "Shipped (marked from WhatsApp)" + (cr.HasValue() ? $", {cr}" : "") + (tr.HasValue() ? $" {tr}" : "") + ".");
            done = next;
        }
        else // deliver
        {
            var open = o.Shipments.Where(x => x.DeliveryDateUtc == null).ToList();
            foreach (var sh in open) await _orders.DeliverAsync(sh, false);
            if (open.Count == 0) o.ShippingStatus = ShippingStatus.Delivered;
            _db.OrderNotes.Add(o, "Delivered (marked from WhatsApp).");
            done = next;
        }
        await _db.SaveChangesAsync();
        return Redirect(Self(id, e, s, done));
    }

    private static string Self(int id, long e, string s, string msg) => $"/chitrio/wa/o/{id}?e={e}&s={Uri.EscapeDataString(s)}&msg={msg}";

    private PackGate Gate => HttpContext.RequestServices.GetRequiredService<ChPack>().Get();
    private bool Hi => _settings.OwnerLanguage is not "en" && Gate.Hindi;
    private string T2(string hi, string en) => Hi ? hi : en;
    private static string H(string s) => WebUtility.HtmlEncode(s ?? "");

    private string OwnerBody(Order o, long e, string s, string msg, string a)
    {
        bool packed = o.GenericAttributes.Get<string>(WaStage.GaPacked).HasValue();
        string next = WaStage.NextStep(o.OrderStatus, o.ShippingStatus, packed);
        var addr = o.ShippingAddress ?? o.BillingAddress;
        var sb = new StringBuilder();
        if (msg.HasValue())
        {
            string m = msg switch
            {
                "accept" => T2("ऑर्डर पक्का हो गया ✓", "Order accepted ✓"),
                "pack" => T2("पैक हो गया ✓", "Marked as packed ✓"),
                "ship" => T2("रवाना हो गया ✓ ग्राहक को WhatsApp पर बता दिया जाएगा.", "Marked as shipped ✓ The buyer will get a WhatsApp update."),
                "deliver" => T2("पहुंच गया ✓", "Marked as delivered ✓"),
                "cancel" => T2("ऑर्डर रद्द कर दिया.", "Order cancelled."),
                "codok" => T2("ग्राहक की पुष्टि दर्ज हो गई ✓ अब ऑर्डर पक्का करें.", "Buyer confirmation saved ✓ You can accept the order now."),
                _ => T2("यह कदम पहले ही हो चुका है.", "This step was already done."),
            };
            sb.Append($"<div class=\"ok\">{H(m)}</div>");
        }
        string money = WaStage.Money(o.OrderTotal * (o.CurrencyRate > 0 ? o.CurrencyRate : 1), o.CustomerCurrencyCode);
        sb.Append($"<h1>{T2("ऑर्डर", "Order")} #{H(o.GetOrderNumber())}</h1>");
        sb.Append($"<div class=\"total\">{H(money)} <span class=\"pill\">{H(WaStage.PaymentLabel(o.PaymentMethodSystemName, o.PaymentStatus, Hi))}</span></div>");
        sb.Append("<ul class=\"items\">");
        foreach (var i in o.OrderItems) sb.Append($"<li><span>{H(i.Product?.Name)}</span><b>x{i.Quantity}</b></li>");
        sb.Append("</ul>");
        if (addr != null)
        {
            string phone = addr.PhoneNumber ?? o.BillingAddress?.PhoneNumber;
            sb.Append($"<div class=\"card\"><b>{H((addr.FirstName + " " + addr.LastName).Trim())}</b><br>{H(addr.Address1)}{(addr.Address2.HasValue() ? ", " + H(addr.Address2) : "")}<br>{H(addr.City)} {H(addr.ZipPostalCode)}");
            if (phone.HasValue()) sb.Append($"<div class=\"row\"><a class=\"btn ghost\" href=\"tel:{H(phone)}\">📞 {T2("कॉल करें", "Call")}</a><a class=\"btn ghost\" href=\"https://wa.me/{H(new string(phone.Where(char.IsDigit).ToArray()))}\">💬 WhatsApp</a></div>");
            sb.Append("</div>");
        }
        string action = $"/chitrio/wa/o/{o.Id}?e={e}&s={Uri.EscapeDataString(s)}";
        bool hold = WaCod.Hold(o) && next == WaStage.StepAccept;
        sb.Append(WaCod.Card(o, Hi, hold ? action : null));
        sb.Append(Steps(next));
        if (next == WaStage.StepDone)
        {
            sb.Append($"<p class=\"muted center\">{T2("इस ऑर्डर में अब कुछ करना बाकी नहीं है.", "Nothing left to do on this order.")}</p>");
        }
        else
        {
            string label = next switch
            {
                WaStage.StepAccept => T2("✓ ऑर्डर पक्का करें", "✓ Accept order"),
                WaStage.StepPack => T2("📦 पैक हो गया", "📦 Mark as packed"),
                WaStage.StepShip => T2("🚚 रवाना कर दिया", "🚚 Mark as shipped"),
                _ => T2("🏠 पहुंच गया", "🏠 Mark as delivered"),
            };
            if (!hold) {
            sb.Append($"<form method=\"post\" action=\"{H(action)}\"><input type=\"hidden\" name=\"step\" value=\"{next}\">");
            if (next == WaStage.StepShip)
            {
                sb.Append($"<label>{T2("कूरियर (जरूरी नहीं)", "Courier (optional)")}</label><input name=\"courier\" maxlength=\"60\" placeholder=\"{T2("जैसे Delhivery, या खुद", "e.g. Delhivery, or self")}\">");
                sb.Append($"<label>{T2("ट्रैकिंग नंबर (जरूरी नहीं)", "Tracking number (optional)")}</label><input name=\"tracking\" maxlength=\"80\" inputmode=\"text\">");
            }
            sb.Append($"<button class=\"btn big{(a == next ? " pulse" : "")}\" type=\"submit\">{label}</button></form>");
            }
            if (next is WaStage.StepAccept or WaStage.StepPack or WaStage.StepShip)
                sb.Append($"<form method=\"post\" action=\"{H(action)}\" onsubmit=\"return confirm('{T2("ऑर्डर रद्द करें?", "Cancel this order?")}')\"><input type=\"hidden\" name=\"step\" value=\"cancel\"><button class=\"btn link\" type=\"submit\">{T2("ऑर्डर रद्द करें", "Cancel order")}</button></form>");
        }
        sb.Append($"<p class=\"muted center\"><a href=\"/admin/order/edit/{o.Id}\">{T2("Admin में पूरा ऑर्डर", "Full order in admin")}</a></p>");
        return sb.ToString();
    }

    private string Steps(string next)
    {
        string[] keys = { WaStage.StepAccept, WaStage.StepPack, WaStage.StepShip, WaStage.StepDeliver };
        string[] names = Hi ? new[] { "पक्का", "पैक", "रवाना", "पहुंचा" } : new[] { "Accepted", "Packed", "Shipped", "Delivered" };
        int at = next == WaStage.StepDone ? keys.Length : Array.IndexOf(keys, next);
        var sb = new StringBuilder("<ol class=\"steps\">");
        for (int i = 0; i < keys.Length; i++) sb.Append($"<li class=\"{(i < at ? "done" : i == at ? "now" : "")}\">{names[i]}</li>");
        return sb.Append("</ol>").ToString();
    }

    // ------------------------------------------------------------------------------------------ buyer --

    [HttpGet("chitrio/wa/t/{id:int}")]
    public async Task<IActionResult> Track(int id, long e, string s)
    {
        var o = Valid(WaLinks.Track, id, e, s) ? await LoadAsync(id) : null;
        bool hi = o != null && (await _db.Languages.AsNoTracking().Where(l => l.Id == o.CustomerLanguageId).Select(l => l.LanguageCulture).FirstOrDefaultAsync() ?? "").StartsWith("hi");
        string B(string h, string en) => hi ? h : en;
        if (o == null) return Page(B("यह लिंक पुराना हो गया है.", "This link has expired. Please open the shop."), null, 410, "/");
        string stage = WaStage.Of(o.OrderStatus, o.ShippingStatus);
        string status = stage switch
        {
            WaStage.Delivered => B("पहुंच गया ✓", "Delivered ✓"),
            WaStage.Shipped => B("रास्ते में है 🚚", "On the way 🚚"),
            WaStage.Cancelled => B("रद्द", "Cancelled"),
            _ => o.OrderStatus == OrderStatus.Processing ? B("दुकान ने पक्का किया, तैयार हो रहा है", "Confirmed by the shop, getting ready") : B("मिल गया, दुकान जल्दी पक्का करेगी", "Received, the shop will confirm soon"),
        };
        var sb = new StringBuilder();
        sb.Append($"<h1>{B("ऑर्डर", "Order")} #{H(o.GetOrderNumber())}</h1><div class=\"ok\">{H(status)}</div>");
        sb.Append("<ul class=\"items\">");
        foreach (var i in o.OrderItems) sb.Append($"<li><span>{H(i.Product?.Name)}</span><b>x{i.Quantity}</b></li>");
        sb.Append($"</ul><div class=\"total\">{H(WaStage.Money(o.OrderTotal * (o.CurrencyRate > 0 ? o.CurrencyRate : 1), o.CustomerCurrencyCode))}</div>");
        var sh = o.Shipments.OrderByDescending(x => x.CreatedOnUtc).FirstOrDefault();
        if (sh?.TrackingNumber.HasValue() == true)
            sb.Append($"<div class=\"card\">{B("ट्रैकिंग नंबर", "Tracking number")}: <b>{H(sh.TrackingNumber)}</b>{(sh.TrackingUrl.HasValue() ? $"<br><a href=\"{H(sh.TrackingUrl)}\" rel=\"noopener\">{B("ट्रैक करें", "Track")}</a>" : "")}</div>");
        sb.Append($"<a class=\"btn big\" href=\"/\">{B("दुकान देखें", "Visit the shop")}</a>");
        return Page(null, sb.ToString(), 200, null, hi);
    }

    [HttpGet("chitrio/wa/c/{id:int}")]
    public async Task<IActionResult> Cart(int id, long e, string s)
    {
        if (!Valid(WaLinks.Cart, id, e, s)) return Redirect("/cart");
        var c = await _db.Customers.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted && x.Active);
        // Guests only: their cart belongs to a browser cookie, so this phone gets that cookie. A registered buyer logs in.
        if (c != null && !c.IsRegistered() && !c.IsSystemAccount) _customers.AppendVisitorCookie(c);
        return Redirect("/cart");
    }

    // ------------------------------------------------------------------------------------------ opt-in --

    [HttpPost("chitrio/wa/optin"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> OptIn(bool optin, string phone)
    {
        if (!Gate.WhatsAppOptIn) return NotFound();
        // Same-site only: the box posts from the checkout page.
        var origin = Request.Headers.Origin.ToString().NullEmpty() ?? Request.Headers.Referer.ToString();
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var o) || !string.Equals(o.Host, Request.Host.Host, StringComparison.OrdinalIgnoreCase))
            return StatusCode(403);
        var customer = Services.WorkContext.CurrentCustomer;
        if (customer == null || customer.IsSystemAccount) return StatusCode(403);
        string digits = new((phone ?? "").Where(ch => char.IsDigit(ch) || ch == '+').ToArray());
        if (optin)
        {
            customer.GenericAttributes.Set(WaStage.GaCustomerOptIn, DateTime.UtcNow.ToString("o"));
            customer.GenericAttributes.Set("ChitrioWa.OptOutUtc", (string)null);
            if (digits.Count(char.IsDigit) is >= 10 and <= 15) customer.GenericAttributes.Set(WaStage.GaCustomerPhone, digits);
        }
        else
        {
            customer.GenericAttributes.Set(WaStage.GaCustomerOptIn, (string)null);
            customer.GenericAttributes.Set("ChitrioWa.OptOutUtc", DateTime.UtcNow.ToString("o"));
        }
        await _db.SaveChangesAsync();
        return Json(new { ok = true, optin });
    }

    // ------------------------------------------------------------------------------------------ page --

    private ContentResult Page(string message, string body, int status = 200, string home = null, bool? hindi = null)
    {
        bool hi = hindi ?? Hi;
        string name = H(Services.StoreContext.CurrentStore.Name);
        var html = $$"""
<!DOCTYPE html><html lang="{{(hi ? "hi" : "en")}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="robots" content="noindex,nofollow"><meta name="referrer" content="no-referrer"><title>{{name}}</title>
<style>
*{box-sizing:border-box}body{margin:0;font:16px/1.45 system-ui,-apple-system,"Segoe UI",Roboto,"Noto Sans Devanagari",sans-serif;background:#f6f5f2;color:#1f2937}
.wrap{max-width:480px;margin:0 auto;padding:16px 16px 40px}.shop{font-weight:700;color:#6b7280;font-size:14px;margin:4px 0 10px}
h1{font-size:24px;margin:4px 0}.total{font-size:22px;font-weight:700;margin:6px 0 12px}.pill{font-size:12px;font-weight:600;background:#fef3c7;color:#92400e;border-radius:999px;padding:3px 10px;vertical-align:middle}
.items{list-style:none;padding:0;margin:0 0 12px;background:#fff;border-radius:14px;box-shadow:0 1px 2px #0001}.items li{display:flex;justify-content:space-between;gap:10px;padding:12px 14px;border-bottom:1px solid #f1f1f1}.items li:last-child{border:0}
.card{background:#fff;border-radius:14px;padding:12px 14px;margin:0 0 12px;box-shadow:0 1px 2px #0001}.row{display:flex;gap:8px;margin-top:10px}
.btn{display:block;width:100%;text-align:center;border:0;border-radius:14px;padding:16px;font-size:18px;font-weight:700;background:#16a34a;color:#fff;text-decoration:none;margin:10px 0;cursor:pointer}
.btn.ghost{background:#eef2ff;color:#3730a3;font-size:15px;padding:10px;margin:0}.btn.link{background:none;color:#b91c1c;font-size:15px;font-weight:600;padding:8px}
.pulse{box-shadow:0 0 0 4px #bbf7d0}.ok{background:#dcfce7;color:#14532d;border-radius:12px;padding:12px 14px;margin:0 0 12px;font-weight:600}
.muted{color:#6b7280;font-size:14px}.center{text-align:center}label{display:block;font-size:14px;color:#4b5563;margin:8px 0 4px}
input{width:100%;font-size:16px;padding:12px;border:1px solid #d1d5db;border-radius:10px}
.steps{display:flex;list-style:none;padding:0;margin:6px 0 4px;gap:4px;counter-reset:s}.steps li{flex:1;text-align:center;font-size:12px;color:#9ca3af;padding-top:26px;position:relative}
.steps li:before{counter-increment:s;content:counter(s);position:absolute;top:0;left:50%;transform:translateX(-50%);width:22px;height:22px;border-radius:50%;background:#e5e7eb;color:#6b7280;line-height:22px;font-weight:700}
.steps li.done{color:#15803d}.steps li.done:before{content:"✓";background:#16a34a;color:#fff}.steps li.now{color:#111827;font-weight:700}.steps li.now:before{background:#111827;color:#fff}
</style></head><body><div class="wrap"><div class="shop">{{name}}</div>
{{(message != null ? $"<div class=\"card\">{H(message)}</div>" + (home != null ? $"<a class=\"btn big\" href=\"{home}\">{(hi ? "दुकान खोलें" : "Open the shop")}</a>" : "") : body)}}
</div></body></html>
""";
        Response.Headers.CacheControl = "no-store";
        return new ContentResult { Content = html, ContentType = "text/html; charset=utf-8", StatusCode = status };
    }
}
