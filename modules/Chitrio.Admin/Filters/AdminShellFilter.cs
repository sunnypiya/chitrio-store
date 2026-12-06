using System.Net;
using System.Text.Json;
using Chitrio.Admin.Settings;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core;
using Smartstore.Core.Widgets;

namespace Chitrio.Admin.Filters;

/// <summary>
/// Puts the Chitrio look on every admin page: fonts, colours (admin.css), favicon, app manifest, and the phone app shell
/// (bottom tabs, back button, cards instead of wide tables: admin.js). Never breaks a page: any failure = stock admin.
/// </summary>
public class AdminShellFilter : IActionFilter
{
    public const string Version = "13";
    private readonly ChitrioAdminSettings _settings;
    private readonly IWidgetProvider _widgets;
    private readonly IWorkContext _workContext;

    private readonly Services.ChPack _pack;

    public AdminShellFilter(ChitrioAdminSettings settings, IWidgetProvider widgets, IWorkContext workContext, Services.ChPack pack)
    {
        _pack = pack;
        _settings = settings;
        _widgets = widgets;
        _workContext = workContext;
    }

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (!_settings.BrandingEnabled)
        {
            return;
        }

        try
        {
            const string m = "/Modules/Chitrio.Admin/";
            _widgets.RegisterHtml("head", new HtmlString(
                "<link rel=\"preconnect\" href=\"https://fonts.googleapis.com\" /><link rel=\"preconnect\" href=\"https://fonts.gstatic.com\" crossorigin />" +
                "<link rel=\"stylesheet\" href=\"https://fonts.googleapis.com/css2?family=DM+Sans:opsz,wght@9..40,400;9..40,500;9..40,600;9..40,700&family=Mukta:wght@400;500;600;700&display=swap\" />" +
                $"<link rel=\"stylesheet\" href=\"{m}admin.css?v={Version}\" />" +
                $"<link rel=\"icon\" type=\"image/png\" sizes=\"32x32\" href=\"{m}brand/favicon-32.png\" />" +
                $"<link rel=\"apple-touch-icon\" href=\"{m}brand/apple-touch-icon.png\" />" +
                $"<link rel=\"manifest\" href=\"{m}manifest.json?v={Version}\" />" +
                "<meta name=\"theme-color\" content=\"#3a1d10\" />" +
                "<meta name=\"mobile-web-app-capable\" content=\"yes\" /><meta name=\"apple-mobile-web-app-capable\" content=\"yes\" />" +
                "<meta name=\"apple-mobile-web-app-status-bar-style\" content=\"black-translucent\" /><meta name=\"apple-mobile-web-app-title\" content=\"Shop admin\" />"));

            var rv = context.RouteData.Values;
            var controller = rv["controller"] as string ?? "";
            var action = rv["action"] as string ?? "";
            var hindi = string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);

            var gate = _pack.Get();
            var cfg = new
            {
                // false outside India: no one-tap Hindi switch on the home screen
                hindiOk = gate.Hindi,
                lang = hindi ? "hi" : "en",
                page = (controller + "." + action).ToLowerInvariant(),
                t = hindi
                    ? new { home = "होम", orders = "ऑर्डर", products = "प्रोडक्ट", customers = "ग्राहक", more = "और", back = "वापस", easy = "Easy mode", brand = "Chitrio Store", admin = "दुकान एडमिन" }
                    : new { home = "Home", orders = "Orders", products = "Products", customers = "Customers", more = "More", back = "Back", easy = "Easy mode", brand = "Chitrio Store", admin = "Shop admin" }
            };

            _widgets.RegisterHtml("end", new HtmlString(
                $"<script>window.ChxAdmin={JsonSerializer.Serialize(cfg)};</script><script src=\"{m}admin.js?v={Version}\" defer></script>"));

            if (controller.Equals("Home", StringComparison.OrdinalIgnoreCase) && action.Equals("About", StringComparison.OrdinalIgnoreCase))
            {
                var src = WebUtility.HtmlEncode(_settings.SourceCodeUrl.NullEmpty() ?? "https://github.com/sunnypiya/chitrio-store");
                _widgets.RegisterHtml("admin_content_before", new HtmlString(
                    "<div class=\"chx-about card mb-4\"><div class=\"card-body\">" +
                    $"<div class=\"chx-about-head\"><img src=\"{m}brand/icon-192.png\" alt=\"\" width=\"48\" height=\"48\" /><div><h2>Chitrio Store</h2>" +
                    "<div class=\"text-muted\">" + (hindi ? "भारत की छोटी दुकानों के लिए ऑनलाइन दुकान" : gate.IsIndia ? "Online shop software for small Indian shops" : "Online shop software for small shops") + "</div></div></div>" +
                    "<p class=\"mt-3 mb-1\">" + (hindi ? "Smartstore पर आधारित, AGPL-3.0 लाइसेंस। पूरा सोर्स कोड सबके लिए खुला है:" : "Based on Smartstore, AGPL-3.0. The full source code is open for everyone:") + "</p>" +
                    $"<p class=\"mb-1\"><a href=\"{src}\" target=\"_blank\" rel=\"noopener\">{src}</a></p>" +
                    "<p class=\"mb-0 small text-muted\">" + (hindi ? "नीचे मूल सॉफ़्टवेयर और लाइब्रेरी के कॉपीराइट और लाइसेंस नोटिस हैं।" : "Copyright and licence notices of the original software and libraries are below.") + "</p>" +
                    "</div></div>"));
            }
        }
        catch
        {
            // stock admin
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}

/// <summary>Admin login (storefront login page with returnUrl=/admin...): a small "Shop admin" header so owners know where they are.</summary>
public class AdminLoginBrandFilter : IActionFilter
{
    private readonly IWidgetProvider _widgets;
    private readonly IWorkContext _workContext;

    public AdminLoginBrandFilter(IWidgetProvider widgets, IWorkContext workContext)
    {
        _widgets = widgets;
        _workContext = workContext;
    }

    public void OnActionExecuting(ActionExecutingContext context)
    {
        try
        {
            var rv = context.RouteData.Values;
            if (!"Login".Equals(rv["action"] as string, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var ret = context.HttpContext.Request.Query["returnUrl"].ToString();
            if (!ret.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var hindi = string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
            var title = hindi ? "दुकान एडमिन में लॉगिन" : "Log in to your shop admin";
            var sub = hindi ? "Chitrio Store" : "Chitrio Store";
            _widgets.RegisterHtml("end", new HtmlString(
                "<style>.chx-login-badge{display:flex;align-items:center;gap:12px;margin:0 0 16px;padding:12px 14px;border-radius:14px;background:#fff6ec;border:1px solid #f1e2d2}" +
                ".chx-login-badge img{width:40px;height:40px;border-radius:10px}.chx-login-badge b{display:block;color:#3a1d10;font-size:1.05rem}.chx-login-badge span{color:#76695f;font-size:.85rem}</style>" +
                "<script>(function(){try{var f=document.querySelector('form [name=Password]');if(!f)return;var box=f.closest('.card, .login-box, form');if(!box||document.querySelector('.chx-login-badge'))return;" +
                "var d=document.createElement('div');d.className='chx-login-badge';d.innerHTML='<img src=\"/Modules/Chitrio.Admin/brand/icon-192.png\" alt=\"\"><div><b>" + title + "</b><span>" + sub + "</span></div>';" +
                "box.parentNode.insertBefore(d,box);}catch(e){}})();</script>"));
        }
        catch
        {
        }
    }

    public void OnActionExecuted(ActionExecutedContext context) { }
}
