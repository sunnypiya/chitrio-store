using System.Text.Json;
using Chitrio.Storefront.Settings;
using Microsoft.AspNetCore.Mvc;
using Smartstore.Core.Security;
using Smartstore.Web.Controllers;

namespace Chitrio.Storefront.Controllers;

public class PwaController : SmartController
{
    private readonly ChitrioStoreSettings _settings;

    public PwaController(ChitrioStoreSettings settings)
    {
        _settings = settings;
    }

    [HttpGet, Route("manifest.webmanifest")]
    public IActionResult Manifest()
    {
        var store = Services.StoreContext.CurrentStore;
        var name = _settings.AppName.NullEmpty() ?? store.Name;
        const string b = "/Modules/Chitrio.Storefront/brand/";
        var manifest = new Dictionary<string, object>
        {
            ["id"] = "/?source=pwa",
            ["name"] = name,
            ["short_name"] = (_settings.AppShortName.NullEmpty() ?? name).Truncate(12),
            ["description"] = name,
            ["start_url"] = "/?source=pwa",
            ["scope"] = "/",
            ["display"] = "standalone",
            ["orientation"] = "portrait",
            ["background_color"] = _settings.BackgroundColor.NullEmpty() ?? "#ffffff",
            ["theme_color"] = _settings.ThemeColor.NullEmpty() ?? "#e3660b",
            ["lang"] = Services.WorkContext.WorkingLanguage.LanguageCulture,
            ["icons"] = new object[]
            {
                new { src = b + "icon-192.png", sizes = "192x192", type = "image/png", purpose = "any" },
                new { src = b + "icon-512.png", sizes = "512x512", type = "image/png", purpose = "any" },
                new { src = b + "maskable-512.png", sizes = "512x512", type = "image/png", purpose = "maskable" }
            }
        };
        Response.Headers.CacheControl = "public, max-age=3600";
        return Content(JsonSerializer.Serialize(manifest), "application/manifest+json");
    }

    [HttpGet, Route("sw.js")]
    public IActionResult ServiceWorker()
    {
        Response.Headers["Service-Worker-Allowed"] = "/";
        Response.Headers.CacheControl = "no-cache";
        return Content(SwJs, "application/javascript");
    }

    [HttpGet, Route("offline")]
    public IActionResult Offline()
    {
        var name = System.Net.WebUtility.HtmlEncode(_settings.AppName.NullEmpty() ?? Services.StoreContext.CurrentStore.Name);
        // Country gate: plain English outside India.
        if ((HttpContext.RequestServices.GetService(typeof(Chitrio.Storefront.Services.ChPack)) as Chitrio.Storefront.Services.ChPack)?.Get().Hindi == false)
        {
            return Content($$"""
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>{{name}}</title><meta name="theme-color" content="#e3660b">
<style>body{margin:0;font-family:"Segoe UI",system-ui,Roboto,Arial,sans-serif;background:#fff7ef;color:#3a1d10;display:flex;min-height:100vh;align-items:center;justify-content:center;text-align:center}
.b{max-width:340px;padding:24px}img{width:84px;height:84px;border-radius:20px}h1{font-size:22px;margin:16px 0 8px}p{color:#6d5d50;line-height:1.5}
button{margin-top:12px;border:0;border-radius:999px;background:#e3660b;color:#fff;font-weight:600;padding:12px 22px;font-size:15px}</style></head>
<body><div class="b"><img src="/Modules/Chitrio.Storefront/brand/icon-192.png" alt=""><h1>You are offline</h1>
<p>No internet connection. {{name}} opens again as soon as you are back online.</p><button onclick="location.reload()">Try again</button></div></body></html>
""", "text/html; charset=utf-8");
        }
        var html = $$"""
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>{{name}}</title><meta name="theme-color" content="#e3660b">
<style>body{margin:0;font-family:"Segoe UI",system-ui,Roboto,Arial,sans-serif;background:#fff7ef;color:#3a1d10;display:flex;min-height:100vh;align-items:center;justify-content:center;text-align:center}
.b{max-width:340px;padding:24px}img{width:84px;height:84px;border-radius:20px}h1{font-size:22px;margin:16px 0 8px}p{color:#6d5d50;line-height:1.5}
button{margin-top:12px;border:0;border-radius:999px;background:#e3660b;color:#fff;font-weight:600;padding:12px 22px;font-size:15px}</style></head>
<body><div class="b"><img src="/Modules/Chitrio.Storefront/brand/icon-192.png" alt=""><h1>Aap offline hain</h1>
<p>Internet connection nahi mila. Connection wapas aate hi {{name}} khul jayega.</p>
<p>You are offline. Please check your connection.</p><button onclick="location.reload()">Dobara koshish karein</button></div></body></html>
""";
        return Content(html, "text/html; charset=utf-8");
    }

    // Never cache cart, checkout, account, admin, API or payment pages.
    const string SwJs = """
const VERSION = 'chitrio-v1';
const SHELL = ['/offline', '/Modules/Chitrio.Storefront/brand/icon-192.png', '/Modules/Chitrio.Storefront/brand/icon-512.png'];
const NEVER = [/^\/admin/i, /^\/api/i, /^\/odata/i, /^\/cart/i, /^\/checkout/i, /^\/shoppingcart/i, /^\/razorpay/i,
  /^\/login/i, /^\/logout/i, /^\/register/i, /^\/customer/i, /^\/order/i, /^\/wishlist/i, /^\/compare/i,
  /^\/passwordrecovery/i, /^\/hangfire/i, /^\/taskscheduler/i, /^\/sw\.js$/i, /^\/manifest\.webmanifest$/i];
const STATIC = /\.(?:css|js|mjs|woff2?|ttf|otf|eot|png|jpe?g|webp|avif|gif|svg|ico)$/i;

self.addEventListener('install', e => {
  e.waitUntil(caches.open(VERSION).then(c => c.addAll(SHELL)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', e => {
  e.waitUntil(caches.keys()
    .then(keys => Promise.all(keys.filter(k => k !== VERSION).map(k => caches.delete(k))))
    .then(() => self.clients.claim()));
});

self.addEventListener('fetch', e => {
  const req = e.request;
  if (req.method !== 'GET') return;
  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;
  if (NEVER.some(r => r.test(url.pathname))) return;

  if (req.mode === 'navigate') {
    // Pages always come fresh from the network; offline shows the offline page.
    e.respondWith(fetch(req).catch(() => caches.match('/offline')));
    return;
  }

  if (STATIC.test(url.pathname)) {
    // Static assets: cache, refresh in the background.
    e.respondWith(caches.open(VERSION).then(cache => cache.match(req).then(hit => {
      const net = fetch(req).then(res => { if (res.ok && res.type === 'basic') cache.put(req, res.clone()); return res; }).catch(() => hit);
      return hit || net;
    })));
  }
});
""";
}
