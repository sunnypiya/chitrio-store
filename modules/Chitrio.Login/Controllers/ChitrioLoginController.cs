using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text.Json;
using Chitrio.Login.Services;
using Chitrio.Login.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Identity;
using Smartstore.Web.Controllers;

namespace Chitrio.Login.Controllers;

/// <summary>
/// The shop end of the central Chitrio login.
///   GET  /chitrio/login/start?m=google|otp&amp;returnUrl=/checkout/fast   sets this browser's nonce + return path cookie, goes to the broker
///   GET  /chitrio/login/done                                     the broker lands here with #a=&lt;assertion&gt; (fragment: never in server logs)
///   POST /chitrio/login/complete                                 the page above posts the fragment here (same origin)
/// The return path never leaves this shop, so the broker cannot be used as an open redirect.
/// </summary>
public class ChitrioLoginController : PublicController
{
    public const string CookieName = ".Chitrio.Login";
    static readonly TimeSpan CookieLife = TimeSpan.FromMinutes(15);

    private readonly ChitrioLoginSettings _settings;
    private readonly CustomerLinker _linker;
    private readonly JtiStore _jti;
    private readonly SignInManager<Customer> _signIn;
    private readonly IShoppingCartService _cart;

    public ChitrioLoginController(ChitrioLoginSettings settings, CustomerLinker linker, JtiStore jti, SignInManager<Customer> signIn, IShoppingCartService cart)
    {
        _settings = settings; _linker = linker; _jti = jti; _signIn = signIn; _cart = cart;
    }

    bool Hi => string.Equals(Services.WorkContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
    string ShopHost => Request.Host.Host.ToLowerInvariant();

    [HttpGet, Route("chitrio/login/start")]
    public IActionResult Start(string m, string returnUrl)
    {
        var gate = HttpContext.RequestServices.GetRequiredService<ChPack>().Get();
        if (m == "otp" && !gate.IsIndia) return RedirectToRoute("Login");
        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.PublicKeys) || (m != "google" && m != "otp")
            || (m == "google" && !_settings.GoogleEnabled) || (m == "otp" && !_settings.OtpEnabled))
            return RedirectToRoute("Login");

        string nonce = AssertionVerifier.B64U(RandomNumberGenerator.GetBytes(32));
        string back = AssertionVerifier.SafeReturnPath(returnUrl);
        string payload = JsonSerializer.Serialize(new Dictionary<string, object> { ["n"] = nonce, ["r"] = back, ["t"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
        Response.Cookies.Append(CookieName, AssertionVerifier.B64U(System.Text.Encoding.UTF8.GetBytes(payload)), new CookieOptions
        {
            HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/chitrio/login", IsEssential = true, MaxAge = CookieLife,
        });

        var url = QueryHelpers.AddQueryString(_settings.BrokerUrl.TrimEnd('/') + "/api/StoreAuth/login", new Dictionary<string, string>
        {
            ["shop"] = ShopHost, ["n"] = nonce, ["m"] = m, ["name"] = Services.StoreContext.CurrentStore.Name,
            ["lang"] = Hi ? "hi" : "en", ["cc"] = gate.IsIndia ? _settings.DefaultCountry : gate.Country,
        });
        return Redirect(url);
    }

    [HttpGet, Route("chitrio/login/done")]
    public IActionResult Done()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        ViewBag.Hi = Hi;
        return View();
    }

    [HttpPost, Route("chitrio/login/complete"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Complete(string a, string e)
    {
        // The cookie: this browser's nonce + where to go back to. Read once, then gone.
        string nonce = null, back = "/";
        if (Request.Cookies.TryGetValue(CookieName, out var raw) && AssertionVerifier.FromB64U(raw) is { } bytes)
        {
            try
            {
                using var doc = JsonDocument.Parse(bytes);
                nonce = doc.RootElement.GetProperty("n").GetString();
                back = AssertionVerifier.SafeReturnPath(doc.RootElement.GetProperty("r").GetString());
            }
            catch { nonce = null; }
        }
        Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/chitrio/login", Secure = Request.IsHttps, SameSite = SameSiteMode.Lax });

        if (!string.IsNullOrEmpty(e) || string.IsNullOrEmpty(a))
            return Back(e is "cancelled" or "email" ? e : "failed", back);
        if (nonce == null) return Back("expired", back);

        var keys = AssertionVerifier.LoadKeys(_settings.PublicKeys);
        try
        {
            // Verify does every check first and the burn last; the real (database) burn runs right after, so a valid
            // assertion is accepted once even across restarts.
            string usedJti = null; long usedExp = 0;
            var (id, why) = AssertionVerifier.Verify(a, keys, _settings.Issuer, ShopHost, nonce, DateTimeOffset.UtcNow,
                (j, x) => { usedJti = j; usedExp = x; return true; });
            if (id != null && !await _jti.BurnAsync(usedJti, usedExp)) { id = null; why = "replay"; }
            if (id == null)
            {
                Logger.Warn($"Chitrio login refused: {why}.");
                return Back(why is "exp" or "life" ? "expired" : "failed", back);
            }

            var result = await _linker.ResolveAsync(id);
            if (result.Customer == null) return Back(result.Error, back);

            var guest = Services.WorkContext.CurrentCustomer;
            await _signIn.SignInAsync(result.Customer, isPersistent: true);
            if (guest != null && guest.Id != result.Customer.Id) await _cart.MigrateCartAsync(guest, result.Customer);
            await Services.EventPublisher.PublishAsync(new CustomerSignedInEvent { Customer = result.Customer });
            return Redirect(back);
        }
        finally
        {
            foreach (var k in keys.Values) k.Dispose();
        }
    }

    IActionResult Back(string error, string back)
    {
        NotifyWarning(LoginText.Error(Hi, error));
        // Unfinished login: go back to where the shopper was (checkout, cart) or the login page.
        return Redirect(back == "/" ? Url.RouteUrl("Login") : back);
    }
}
