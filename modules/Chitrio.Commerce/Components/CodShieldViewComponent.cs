using System.Net;
using System.Text;
using Chitrio.Commerce.Core;
using Chitrio.Commerce.Filters;
using Chitrio.Commerce.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Data;

namespace Chitrio.Commerce.Components;

/// <summary>
/// COD shield pieces for the Easy owner app (rendered as plain HTML so any module's view can host them):
///   mode "badge"  risk pill on an order card (medium / high only)
///   mode "panel"  risk, reasons in plain words, buyer status and the owner's one-tap actions on the order page
///   mode "home"   the "COD saved" line on the owner's home page
/// While a buyer confirmation is pending, the card's / page's normal next-step button is hidden (CSS :has), so the
/// order does not go to packing before the buyer answers.
/// </summary>
public class CodShieldViewComponent : ViewComponent
{
    private readonly SmartDbContext _db;
    private readonly IAntiforgery _antiforgery;

    public CodShieldViewComponent(SmartDbContext db, IAntiforgery antiforgery)
    {
        _db = db;
        _antiforgery = antiforgery;
    }

    static string E(string s) => WebUtility.HtmlEncode(s ?? "");

    public async Task<IViewComponentResult> InvokeAsync(int orderId = 0, string lang = "hi", string mode = "badge")
    {
        // Country gate: no COD shield pieces in the owner app where the country pack has it off.
        if (HttpContext.RequestServices.GetService(typeof(ChPack)) is ChPack pack && !(await pack.GetAsync()).CodShield) return Html("");
        bool hi = lang != "en";
        string L(string en, string h) => hi ? h : en;

        if (mode == "home")
        {
            var (ok, stopped) = await CodShieldService.SavedAsync(_db, DateTime.UtcNow.AddDays(-7));
            if (ok + stopped == 0) return Html("");
            return Html($"<a class=\"ez-card ez-pad ez-cod-home\" href=\"/easy/cod\" style=\"display:block;margin-top:12px;text-decoration:none;color:inherit\">"
                + $"<b>{E(L("COD saved this week", "इस हफ़्ते COD सुरक्षा"))}:</b> "
                + E(L($"{ok} risky orders confirmed, {stopped} stopped", $"{ok} जोखिम वाले ऑर्डर पक्के, {stopped} रोके")) + "</a>");
        }

        var o = await _db.Orders.AsNoTracking().Include(x => x.BillingAddress).FirstOrDefaultAsync(x => x.Id == orderId);
        if (o == null || o.PaymentMethodSystemName != PaymentRulesFilter.CodSystemName && o.GenericAttributes.Get<string>(CodShieldService.RiskKey) == null)
            return Html("");
        var ga = o.GenericAttributes;
        string level = ga.Get<string>(CodShieldService.RiskKey);
        string state = ga.Get<string>(Events.CodStateKey);
        string action = ga.Get<string>(CodShieldService.ActionKey);
        bool open = o.OrderStatus is OrderStatus.Pending;
        bool hold = open && state is "awaiting" or "advance-check" or "prepay" && action.HasValue() && action != CodRisk.ActNone;
        bool isCod = o.PaymentMethodSystemName == PaymentRulesFilter.CodSystemName;

        string Pill() => level switch
        {
            CodRisk.High => $"<span class=\"ez-pill\" style=\"background:#fde3e0;color:#b3261e\">{E(L("High risk", "ज़्यादा जोखिम"))}</span>",
            CodRisk.Medium => $"<span class=\"ez-pill\" style=\"background:#fff4d6;color:#8a5a00\">{E(L("Medium risk", "मध्यम जोखिम"))}</span>",
            CodRisk.Low => $"<span class=\"ez-pill ok\">{E(L("Low risk", "कम जोखिम"))}</span>",
            _ => ""
        };
        string StateText() => state switch
        {
            "awaiting" when action == CodRisk.ActPrepaid => L("Waiting: buyer can pay online or confirm COD", "इंतज़ार: ग्राहक ऑनलाइन भुगतान करे या COD पक्का करे"),
            "awaiting" when action == CodRisk.ActAdvance => L("Waiting for the buyer's advance", "ग्राहक के एडवांस का इंतज़ार"),
            "awaiting" => L("Waiting for the buyer to confirm", "ग्राहक की पुष्टि का इंतज़ार"),
            "advance-check" => L($"Buyer says the advance is paid (UPI ref {ga.Get<string>(CodShieldService.AdvanceUtrKey)}). Check your UPI app.",
                                 $"ग्राहक ने एडवांस भेजा बताया (UPI रेफ़ {ga.Get<string>(CodShieldService.AdvanceUtrKey)})। अपना UPI ऐप देखें।"),
            "confirmed" => ga.Get<decimal>(CodShieldService.AdvancePaidKey) > 0
                ? L($"Confirmed with advance. Collect {Core.Money.Inr(o.OrderTotal - ga.Get<decimal>(CodShieldService.AdvancePaidKey))} at delivery.",
                    $"एडवांस के साथ पक्का। डिलीवरी पर {Core.Money.Inr(o.OrderTotal - ga.Get<decimal>(CodShieldService.AdvancePaidKey))} लें।")
                : L("Buyer confirmed", "ग्राहक ने पक्का किया"),
            "prepay" => L("Buyer switched to online payment", "ग्राहक ने ऑनलाइन भुगतान चुना"),
            "declined" => L("Stopped: buyer said no or you cancelled", "रोका गया: ग्राहक ने मना किया या आपने रद्द किया"),
            "expired" => L("Stopped: no answer in time", "रोका गया: समय पर जवाब नहीं आया"),
            _ => null
        };

        if (mode == "badge")
        {
            if (level is not (CodRisk.Medium or CodRisk.High)) return Html("");
            var sb0 = new StringBuilder(Pill());
            if (hold) sb0.Append($" <span class=\"ez-pill warn ez-cod-hold\">{E(L("Waiting for buyer", "ग्राहक का इंतज़ार"))}</span>")
                .Append("<style>.ez-order:has(.ez-cod-hold) form[action$=\"/next\"]{display:none}</style>");
            return Html(sb0.ToString());
        }

        // ---- panel
        var tokens = _antiforgery.GetAndStoreTokens(HttpContext);
        string Btn(string act, string text, string cls, string confirm = null) =>
            $"<form method=\"post\" action=\"/easy/cod/{o.Id}/{act}\" style=\"margin-top:8px\"{(confirm != null ? $" onsubmit=\"return confirm('{E(confirm)}')\"" : "")}>"
            + $"<input type=\"hidden\" name=\"{E(tokens.FormFieldName)}\" value=\"{E(tokens.RequestToken)}\" />"
            + $"<button type=\"submit\" class=\"ez-btn {cls} block\" data-busy>{E(text)}</button></form>";

        var sb = new StringBuilder();
        sb.Append($"<div class=\"ez-h\"><h2>{E(L("COD check", "COD जांच"))}</h2><a href=\"/easy/cod\">{E(L("Settings", "सेटिंग"))}</a></div>");
        sb.Append($"<div class=\"ez-card ez-pad ez-codp{(hold ? " hold" : "")}\">");
        if (level != null)
        {
            sb.Append($"<div class=\"ez-order-row\">{Pill()}<span class=\"ez-muted\">{E(L("score", "स्कोर"))} {ga.Get<int>(CodShieldService.ScoreKey)}</span></div>");
            var reasons = CodRisk.ReasonsFromJson(ga.Get<string>(CodShieldService.WhyKey));
            if (reasons.Count > 0)
            {
                sb.Append("<ul style=\"margin:8px 0 0;padding-left:20px;font-size:14.5px\">");
                foreach (var r in reasons.Take(6))
                    sb.Append($"<li style=\"color:{(r.Points < 0 ? "#1e7a46" : "inherit")}\">{E(hi ? r.Hi : r.En)}</li>");
                sb.Append("</ul>");
            }
        }
        var st = StateText();
        if (st != null) sb.Append($"<p style=\"margin:10px 0 0;font-weight:700\">{E(st)}</p>");
        if (hold && DateTime.TryParse(ga.Get<string>(CodShieldService.DueKey), null, System.Globalization.DateTimeStyles.RoundtripKind, out var due))
            sb.Append($"<p class=\"ez-muted\" style=\"margin:2px 0 0\">{E(L("Answer due by", "जवाब की आख़िरी समय सीमा"))} {E(due.AddMinutes(330).ToString("d MMM, h:mm tt", System.Globalization.CultureInfo.InvariantCulture))}</p>");

        if (hold && open)
        {
            var phone = CodRisk.Phone10(o.BillingAddress?.PhoneNumber);
            var link = ga.Get<string>(Events.CodConfirmUrlKey);
            if (phone != null && link.HasValue())
            {
                var text = L($"Namaste, this is about your Cash on Delivery order #{o.GetOrderNumber()} of {Core.Money.Inr(o.OrderTotal)}. Please confirm it here so we can send it: {link}",
                             $"नमस्ते, आपके कैश ऑन डिलीवरी ऑर्डर #{o.GetOrderNumber()} ({Core.Money.Inr(o.OrderTotal)}) के बारे में। कृपया यहाँ पक्का करें ताकि हम इसे भेज सकें: {link}");
                sb.Append($"<a class=\"ez-btn wa block\" style=\"margin-top:12px\" href=\"https://wa.me/91{phone}?text={Uri.EscapeDataString(text)}\" target=\"_blank\" rel=\"noopener\">{E(L("Ask on WhatsApp", "WhatsApp पर पूछें"))}</a>");
            }
            if (state == "advance-check") sb.Append(Btn("advance-ok", L("Advance received", "एडवांस मिल गया"), "pri"));
            else sb.Append(Btn("confirm", L("Buyer confirmed on call", "ग्राहक ने कॉल पर पक्का किया"), "pri"));
            sb.Append(Btn("cancel", L("Cancel this order", "यह ऑर्डर रद्द करें"), "danger", L("Cancel this order?", "यह ऑर्डर रद्द करें?")));
        }
        else if (isCod && o.ShippingStatus is ShippingStatus.Shipped or ShippingStatus.Delivered && ga.Get<string>(CodShieldService.OutcomeKey) == null
                 && o.PaymentStatus != Smartstore.Core.Checkout.Payment.PaymentStatus.Paid)
        {
            sb.Append($"<p class=\"ez-muted\" style=\"margin:10px 0 0\">{E(L("Parcel came back? Mark it, so this number and pincode score higher next time.", "पार्सल वापस आया? मार्क करें, ताकि अगली बार इस नंबर और पिनकोड का जोखिम ज़्यादा दिखे।"))}</p>");
            sb.Append(Btn("rto", L("Parcel came back (RTO)", "पार्सल वापस आया (RTO)"), "danger", L("Mark this parcel as returned?", "इस पार्सल को वापस आया मार्क करें?")));
        }
        else if (ga.Get<string>(CodShieldService.OutcomeKey) == "rto")
        {
            sb.Append($"<p style=\"margin:10px 0 0;font-weight:700;color:#b3261e\">{E(L("Parcel came back (RTO)", "पार्सल वापस आया (RTO)"))}</p>");
        }
        sb.Append("</div>");
        if (hold) sb.Append("<style>body:has(.ez-codp.hold) .ez-sticky{display:none}</style>");
        if (level == null && sb.Length < 400) return Html("");
        return Html(sb.ToString());
    }

    static HtmlContentViewComponentResult Html(string s) => new(new HtmlString(s));
}
