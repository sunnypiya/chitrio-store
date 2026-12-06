using System.Net;
using Chitrio.WhatsApp.Settings;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core;
using Smartstore.Core.Widgets;

namespace Chitrio.WhatsApp.Filters;

/// <summary>
/// Puts one small opt-in box on the checkout pages: "Send me order updates on WhatsApp". Unticked by default (the buyer's
/// own tick is the consent). Zones: checkout_billing_address_bottom, checkout_confirm_top, and chitrio_whatsapp_optin
/// for a custom (one-page) checkout. A tick is saved at once (POST /chitrio/wa/optin), with the phone typed on the page.
/// </summary>
public class CheckoutOptInFilter : IAsyncActionFilter
{
    private static readonly string[] Zones = { "checkout_billing_address_bottom", "checkout_confirm_top", "chitrio_whatsapp_optin" };

    private readonly IWidgetProvider _widgets;
    private readonly ChitrioWaSettings _settings;
    private readonly IWorkContext _work;

    private readonly Services.ChPack _pack;

    public CheckoutOptInFilter(IWidgetProvider widgets, ChitrioWaSettings settings, IWorkContext work, Services.ChPack pack)
    {
        _pack = pack;
        _widgets = widgets;
        _settings = settings;
        _work = work;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        try
        {
            var req = context.HttpContext.Request;
            string controller = context.ActionDescriptor.RouteValues.TryGetValue("controller", out var c) ? c : "";
            string area = context.ActionDescriptor.RouteValues.TryGetValue("area", out var a) ? a : null;
            if (_settings.Enabled && _settings.BuyerUpdates && HttpMethods.IsGet(req.Method) && area.IsEmpty()
                && controller.Contains("Checkout", StringComparison.OrdinalIgnoreCase) && !req.IsAjax()
                // Country gate: no WhatsApp opt-in box where the country pack has it off (US, Canada: updates go by email).
                && (await _pack.GetAsync()).WhatsAppOptIn)
            {
                var customer = _work.CurrentCustomer;
                bool on = customer.GenericAttributes.Get<string>(Services.WaStage.GaCustomerOptIn).HasValue();
                bool hi = (_work.WorkingLanguage?.LanguageCulture ?? "").StartsWith("hi", StringComparison.OrdinalIgnoreCase);
                bool ticked = on || (_settings.OptInPreChecked && customer.GenericAttributes.Get<string>("ChitrioWa.OptOutUtc").IsEmpty());
                string label = hi ? "ऑर्डर के अपडेट WhatsApp पर भेजें" : "Send me order updates on WhatsApp";
                string sub = hi ? "ऑर्डर पक्का होने, रवाना होने और पहुंचने पर. कभी भी STOP लिखकर बंद करें."
                                : "When your order is confirmed, on the way and delivered. Reply STOP any time.";
                string html =
                    "<div class=\"chitrio-wa-optin\" style=\"margin:12px 0;padding:12px 14px;border:1px solid #bbf7d0;background:#f0fdf4;border-radius:12px\">" +
                    "<label style=\"display:flex;gap:10px;align-items:flex-start;margin:0;cursor:pointer;font-weight:600;color:#14532d\">" +
                    $"<input type=\"checkbox\" class=\"chitrio-wa-optin-box\" style=\"width:20px;height:20px;margin-top:2px;flex:none\"{(ticked ? " checked" : "")} data-url=\"/chitrio/wa/optin\" data-auto=\"{(ticked && !on ? "1" : "0")}\" />" +
                    "<span><svg width=\"16\" height=\"16\" viewBox=\"0 0 24 24\" fill=\"#16a34a\" style=\"vertical-align:-2px;margin-right:4px\" aria-hidden=\"true\"><path d=\"M12 2a10 10 0 0 0-8.6 15.1L2 22l5-1.3A10 10 0 1 0 12 2Zm5.3 14.2c-.2.6-1.3 1.2-1.8 1.2-.5.1-1 .1-3.3-.8-2.8-1.1-4.6-4-4.7-4.2-.1-.2-1.1-1.5-1.1-2.8s.7-2 .9-2.3c.2-.3.5-.3.7-.3h.5c.2 0 .4 0 .6.5l.8 2c.1.2.1.4 0 .5l-.4.6c-.1.2-.3.3-.1.6.2.3.8 1.3 1.7 2.1 1.2 1 2.1 1.3 2.4 1.5.3.1.5.1.6-.1l.9-1c.2-.3.4-.2.6-.1l1.9.9c.3.1.5.2.5.3.1.2.1.7-.1 1.4Z\"/></svg>" +
                    WebUtility.HtmlEncode(label) + "<br><small style=\"font-weight:400;color:#166534\">" + WebUtility.HtmlEncode(sub) + "</small></span></label></div>" +
                    "<script src=\"/Modules/Chitrio.WhatsApp/optin.js?v=2\" defer></script>";
                foreach (var z in Zones) _widgets.RegisterHtml(z, new HtmlString(html));
                // A one-page checkout that renders none of the zones above: a hidden copy at the page end that optin.js
                // moves under the phone field (or above the order note). Dropped when a zone copy exists.
                _widgets.RegisterHtml("end", new HtmlString(html.Replace("class=\"chitrio-wa-optin\" style=\"", "class=\"chitrio-wa-optin\" data-float=\"1\" style=\"display:none;")));
            }
        }
        catch { /* never break checkout over the opt-in box */ }

        await next();
    }
}
