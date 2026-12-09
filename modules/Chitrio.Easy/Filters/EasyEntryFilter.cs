using System.Net;
using Chitrio.Easy.Services;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core;
using Smartstore.Core.Identity;
using Smartstore.Core.Security;
using Smartstore.Core.Widgets;

namespace Chitrio.Easy.Filters;

/// <summary>
/// Ways into Easy mode:
///  - storefront: a small "My shop" button for logged-in owners, and a Shop Owner who just logged in lands on /easy;
///  - admin dashboard: an "Easy mode" link at the top.
/// Never breaks a page: any failure just means no button.
/// </summary>
public class EasyEntryFilter : IAsyncActionFilter
{
    private readonly IWorkContext _workContext;
    private readonly IPermissionService _permissions;
    private readonly IWidgetProvider _widgets;

    public EasyEntryFilter(IWorkContext workContext, IPermissionService permissions, IWidgetProvider widgets)
    {
        _workContext = workContext;
        _permissions = permissions;
        _widgets = widgets;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        try
        {
            var customer = _workContext.CurrentCustomer;
            if (customer != null && customer.IsRegistered() && await _permissions.AuthorizeAsync(EasyPermissions.Self, customer))
            {
                var req = context.HttpContext.Request;
                var rv = context.RouteData.Values;
                bool admin = string.Equals(rv["area"] as string, "Admin", StringComparison.OrdinalIgnoreCase);
                var lang = req.Cookies[Controllers.EasyController.LangCookie] ?? (string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "hi");
                var label = WebUtility.HtmlEncode(EasyText.T(lang, "my_shop"));

                if (admin)
                {
                    _widgets.RegisterHtml("admin_dashboard_before", new HtmlString(
                        "<div class=\"alert alert-info d-flex align-items-center justify-content-between\" style=\"gap:12px\">" +
                        "<span><b>Easy mode</b>: phone app for daily work (orders, products, my shop). Hindi + English.</span>" +
                        "<a class=\"btn btn-primary\" href=\"/easy\">Open Easy mode</a></div>"));
                }
                else
                {
                    // A Shop Owner (not admin) coming straight from the login page goes to the owner app. So does a person
                    // whose role a shop gave "chitrioeasyentry" (e.g. a counter role); nobody has that unless a shop grants it.
                    bool home = "Home".Equals(rv["controller"] as string, StringComparison.OrdinalIgnoreCase) && "Index".Equals(rv["action"] as string, StringComparison.OrdinalIgnoreCase);
                    var referer = req.Headers.Referer.ToString();
                    if (home && !customer.IsAdmin()
                        && referer.Contains("/login", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(referer, UriKind.Absolute, out var r) && r.Host == req.Host.Host
                        && (customer.IsInRole(EasyPermissionProvider.ShopOwnerRole) || await _permissions.AuthorizeAsync(EasyPermissions.Entry, customer)))
                    {
                        context.Result = new RedirectResult("/easy");
                        return;
                    }

                    _widgets.RegisterHtml("end", new HtmlString(
                        // Sits above the WhatsApp chat button (theme .ch-wa: 52px at bottom 74px, 84px on product pages, 24px on desktop).
                        "<style>.ch-easy-fab{bottom:calc(138px + env(safe-area-inset-bottom))}body.ch-pdp .ch-easy-fab{bottom:calc(148px + env(safe-area-inset-bottom))}@media(min-width:992px){.ch-easy-fab{bottom:92px!important;right:24px!important}}</style>" +
                        "<a href=\"/easy\" class=\"ch-easy-fab\" style=\"position:fixed;right:12px;z-index:1041;display:flex;align-items:center;gap:6px;" +
                        "background:#1f6f5c;color:#fff;border-radius:999px;padding:8px 14px;font-weight:600;font-size:14px;box-shadow:0 4px 14px rgba(0,0,0,.2);text-decoration:none\">" +
                        "<svg width=\"16\" height=\"16\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2.2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\"><path d=\"M3 9 4.5 4h15L21 9\"/><path d=\"M3 9a3 3 0 0 0 6 0 3 3 0 0 0 6 0 3 3 0 0 0 6 0\"/><path d=\"M5 12v9h14v-9\"/></svg>" +
                        $"<span>{label}</span></a>"));
                }
            }
        }
        catch
        {
            // no button
        }

        await next();
    }
}
