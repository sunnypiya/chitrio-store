using System.IO;
using System.Net;
using Chitrio.Storefront.Settings;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core.Localization;
using Smartstore.Core;
using Smartstore.Core.Stores;
using Smartstore.Core.Widgets;

namespace Chitrio.Storefront.Filters;

/// <summary>Adds manifest link, theme colour, service worker registration, install button and demo notice to storefront pages.</summary>
public class PwaIncludeFilter : IAsyncActionFilter
{
    private readonly ChitrioStoreSettings _settings;
    private readonly IWidgetProvider _widgetProvider;
    private readonly ILocalizationService _loc;
    private readonly IWorkContext _workContext;
    private readonly IStoreContext _storeContext;

    public PwaIncludeFilter(ChitrioStoreSettings settings, IWidgetProvider widgetProvider, ILocalizationService loc, IWorkContext workContext, IStoreContext storeContext)
    {
        _settings = settings;
        _widgetProvider = widgetProvider;
        _loc = loc;
        _workContext = workContext;
        _storeContext = storeContext;
    }

    const string DefaultDemoNotice = "Demo store: sample products, orders are not delivered";
    const string DefaultDemoNoticeHi = "डेमो दुकान: सैंपल प्रोडक्ट, ऑर्डर डिलीवर नहीं होते";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var hi = string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
        // Country gate: India shops get today's defaults. Abroad there is no UPI line, and Cash on Delivery only where the pack allows it.
        var gate = (context.HttpContext.RequestServices.GetService(typeof(Services.ChPack)) as Services.ChPack)?.Get() ?? Services.PackGate.India;
        if (!gate.Hindi) hi = false;

        // Announcement bar: one compact line, messages rotate (demo notice first).
        var msgs = new List<string>();
        var notice = hi ? _settings.DemoNoticeHi.NullEmpty() ?? (_settings.DemoNotice == DefaultDemoNotice ? DefaultDemoNoticeHi : _settings.DemoNotice) : _settings.DemoNotice;
        if (notice.HasValue()) msgs.Add(notice);
        var ann = (hi ? _settings.AnnouncementHi.NullEmpty() : null) ?? _settings.Announcement.NullEmpty()
            ?? (!gate.IsIndia ? (gate.CodAllowed ? "Cash on Delivery available" : "")
                : hi ? "कैश ऑन डिलीवरी उपलब्ध|UPI, कार्ड या कैश से भुगतान करें" : "Cash on Delivery available|Pay by UPI, cards or cash");
        msgs.AddRange(ann.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (msgs.Count > 0)
        {
            var items = string.Concat(msgs.Select((m, i) => $"<span class=\"ch-ann-msg{(i == 0 ? " on" : "")}\">{WebUtility.HtmlEncode(m)}</span>"));
            _widgetProvider.RegisterHtml("start", new HtmlString(
                $"<div class=\"ch-ann chitrio-demo-ribbon\" role=\"note\">{items}</div>" +
                (msgs.Count > 1 ? "<script>(function(){var m=document.querySelectorAll('.ch-ann-msg'),i=0;if(m.length<2)return;setInterval(function(){m[i].classList.remove('on');i=(i+1)%m.length;m[i].classList.add('on');},3500);})();</script>" : "")));
        }

        var rv = context.RouteData.Values;
        if (_settings.HeroImageUrl.HasValue() && "Home".Equals(rv["controller"] as string, StringComparison.OrdinalIgnoreCase)
            && "Index".Equals(rv["action"] as string, StringComparison.OrdinalIgnoreCase))
        {
            var img = WebUtility.HtmlEncode(_settings.HeroImageUrl);
            var mimg = WebUtility.HtmlEncode(_settings.HeroMobileImageUrl.NullEmpty() ?? _settings.HeroImageUrl);
            var link = WebUtility.HtmlEncode(_settings.HeroLink.NullEmpty() ?? "#top-categories-title");
            var storeName = System.Text.RegularExpressions.Regex.Replace(_storeContext.CurrentStore?.Name ?? _settings.AppName ?? "", @"\s*\(Demo\)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var title = WebUtility.HtmlEncode((hi ? _settings.HeroTitleHi.NullEmpty() : null) ?? _settings.HeroTitle.NullEmpty() ?? storeName);
            var sub = WebUtility.HtmlEncode((hi ? _settings.HeroSubtitleHi.NullEmpty() : null) ?? _settings.HeroSubtitle.NullEmpty() ?? (!gate.IsIndia ? (gate.CodAllowed ? "Order online. Pay by card or Cash on Delivery." : "Order online in a few taps.")
                : hi ? "ऑनलाइन ऑर्डर करें. UPI या कैश ऑन डिलीवरी से भुगतान करें." : "Order online. Pay by UPI or Cash on Delivery."));
            var cta = WebUtility.HtmlEncode((hi ? _settings.HeroCtaHi.NullEmpty() : null) ?? _settings.HeroCta.NullEmpty() ?? (hi ? "अभी खरीदें" : "Shop now"));
            var eyebrow = WebUtility.HtmlEncode(storeName);
            _widgetProvider.RegisterHtml("home_page_top", new HtmlString(
                $"<section class=\"ch-hero\"><a href=\"{link}\" class=\"ch-hero-link\">" +
                $"<picture><source media=\"(max-width: 767.98px)\" srcset=\"{mimg}\" /><img src=\"{img}\" alt=\"\" width=\"1600\" height=\"600\" fetchpriority=\"high\" /></picture>" +
                $"<span class=\"ch-hero-text\"><span class=\"ch-hero-eyebrow\">{eyebrow}</span><span class=\"ch-hero-title\">{title}</span><span class=\"ch-hero-sub\">{sub}</span><span class=\"ch-hero-cta\">{cta} <span aria-hidden=\"true\">&rarr;</span></span></span>" +
                "</a></section>"));
        }

        // Loading feedback for slow networks: top progress bar, image shimmer, busy buttons (wwwroot/loading.html).
        if (LoadingHtml.Value.Length > 0) _widgetProvider.RegisterHtml("head", new HtmlString(LoadingHtml.Value));

        if (_settings.PwaEnabled)
        {
            var color = WebUtility.HtmlEncode(_settings.ThemeColor.NullEmpty() ?? "#e3660b");
            _widgetProvider.RegisterHtml("head", new HtmlString(
                "<link rel=\"manifest\" href=\"/manifest.webmanifest\" />" +
                $"<meta name=\"theme-color\" content=\"{color}\" />" +
                "<meta name=\"mobile-web-app-capable\" content=\"yes\" />" +
                "<meta name=\"apple-mobile-web-app-capable\" content=\"yes\" />" +
                "<meta name=\"apple-mobile-web-app-status-bar-style\" content=\"default\" />" +
                "<link rel=\"apple-touch-icon\" href=\"/Modules/Chitrio.Storefront/brand/apple-touch-icon.png\" />"));

            var label = WebUtility.HtmlEncode(gate.Hindi ? _loc.GetResource("Plugins.Chitrio.Storefront.InstallApp") : "Install app");
            var close = WebUtility.HtmlEncode(_loc.GetResource("Common.Close"));
            _widgetProvider.RegisterHtml("end", new HtmlString(InstallHtml(label, close, color)));
        }

        await next();
    }

    static readonly Lazy<string> LoadingHtml = new(() =>
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Modules", "Chitrio.Storefront", "wwwroot", "loading.html");
            if (!File.Exists(path)) path = Path.Combine(Path.GetDirectoryName(typeof(PwaIncludeFilter).Assembly.Location) ?? "", "wwwroot", "loading.html");
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch
        {
            return "";
        }
    });

    static string InstallHtml(string label, string close, string color) => $$"""
<div id="chitrio-install" style="display:none;position:fixed;left:12px;bottom:calc(76px + env(safe-area-inset-bottom));z-index:1040;align-items:center;gap:2px;background:#fff;border-radius:999px;box-shadow:0 4px 14px rgba(0,0,0,.16);padding:4px">
  <button type="button" id="chitrio-install-btn" style="border:0;border-radius:999px;background:var(--primary, {{color}});color:#fff;font-weight:600;padding:6px 12px;font-size:13px;white-space:nowrap;display:flex;align-items:center;gap:6px">
    <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3v12"/><path d="m7 10 5 5 5-5"/><path d="M5 21h14"/></svg>
    <span>{{label}}</span>
  </button>
  <button type="button" id="chitrio-install-close" aria-label="{{close}}" style="border:0;background:transparent;color:#6d5d50;font-size:17px;line-height:1;padding:4px 8px">&times;</button>
</div>
<script>
(function(){
  if ('serviceWorker' in navigator) {
    window.addEventListener('load', function(){ navigator.serviceWorker.register('/sw.js', { scope: '/' }).catch(function(){}); });
  }
  var box = document.getElementById('chitrio-install'), deferred = null;
  var standalone = window.matchMedia('(display-mode: standalone)').matches || window.navigator.standalone;
  var mobile = window.matchMedia('(max-width: 991.98px)').matches && !/^\/(cart|checkout|razorpay|login|register|customer|order)/i.test(location.pathname) && !document.body.classList.contains('ch-pdp');
  function dismissed(){ try { return localStorage.getItem('chitrio-install-dismissed') === '1'; } catch(e){ return false; } }
  window.addEventListener('beforeinstallprompt', function(e){
    e.preventDefault(); deferred = e;
    if (!standalone && mobile && !dismissed()) box.style.display = 'flex';
  });
  document.getElementById('chitrio-install-btn').addEventListener('click', function(){
    if (!deferred) return;
    deferred.prompt();
    deferred.userChoice.finally(function(){ deferred = null; box.style.display = 'none'; });
  });
  document.getElementById('chitrio-install-close').addEventListener('click', function(){
    box.style.display = 'none'; try { localStorage.setItem('chitrio-install-dismissed', '1'); } catch(e){}
  });
  window.addEventListener('appinstalled', function(){ box.style.display = 'none'; });
})();
</script>
""";
}
