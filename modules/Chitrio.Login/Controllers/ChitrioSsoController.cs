using Chitrio.Login.Services;
using Chitrio.Login.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Smartstore.Core.Identity;
using Smartstore.Engine.Modularity;
using Smartstore.Web.Controllers;

namespace Chitrio.Login.Controllers;

/// <summary>
/// Owner sign-in from the Chitrio app ("Open admin"): no admin password anywhere.
///   GET  /chitrio/sso            the Chitrio app sends the owner here with #t=&lt;link&gt; (fragment: never in server logs)
///   POST /chitrio/sso/complete   the page above posts the fragment here (same origin); checks it, burns it, signs in
///   GET  /chitrio/sso/ping       tiny JSON for the control plane's health check (no database, no page render)
/// The link is single use (its id is burned in this shop's database), lasts at most 10 minutes and is bound to this
/// shop's host. The shop holds only the PUBLIC key (ChitrioLoginSettings.PublicKeys), so it can check a link but a copy
/// of its database can never make one.
/// </summary>
public class ChitrioSsoController : PublicController
{
    private readonly ChitrioLoginSettings _settings;
    private readonly JtiStore _jti;
    private readonly OwnerAccount _owner;
    private readonly SignInManager<Customer> _signIn;
    private readonly IModuleCatalog _modules;

    public ChitrioSsoController(ChitrioLoginSettings settings, JtiStore jti, OwnerAccount owner, SignInManager<Customer> signIn, IModuleCatalog modules)
    {
        _settings = settings; _jti = jti; _owner = owner; _signIn = signIn; _modules = modules;
    }

    bool Hi => string.Equals(Services.WorkContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
    bool On => _settings.Enabled && _settings.OwnerSsoEnabled && !string.IsNullOrWhiteSpace(_settings.PublicKeys);
    bool HasEasy => _modules.GetModuleByName("Chitrio.Easy", true) != null;

    [HttpGet, Route("chitrio/sso/ping")]
    public IActionResult Ping()
    {
        Response.Headers.CacheControl = "no-store";
        return Json(new { ok = true, release = "chitrio-store " + SmartstoreVersion.CurrentFullVersion, sso = On, easy = HasEasy });
    }

    [HttpGet, Route("chitrio/sso")]
    public IActionResult Go()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers["X-Frame-Options"] = "DENY";
        ViewBag.Hi = Hi;
        ViewBag.Error = (string)TempData["ChitrioSsoError"];
        return View();
    }

    [HttpPost, Route("chitrio/sso/complete"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Complete(string t)
    {
        Response.Headers.CacheControl = "no-store";
        if (!On) return Fail("off");
        if (string.IsNullOrEmpty(t)) return Fail("missing");

        var keys = AssertionVerifier.LoadKeys(_settings.PublicKeys);
        try
        {
            // Every check first, the burn last; the real (database) burn runs right after, so a valid link works once
            // even across restarts and across two tabs racing each other (unique index).
            string usedJti = null; long usedExp = 0;
            var (link, why) = OwnerLinkVerifier.Verify(t, keys, _settings.Issuer, Request.Host.Host.ToLowerInvariant(), DateTimeOffset.UtcNow,
                (j, x) => { usedJti = j; usedExp = x; return true; });
            if (link != null && !await _jti.BurnAsync(usedJti, usedExp)) { link = null; why = "replay"; }
            if (link == null)
            {
                Logger.Warn($"Chitrio owner sign-in refused: {why}.");
                return Fail(why is "exp" or "life" ? "expired" : why == "replay" ? "used" : "failed");
            }

            var account = await _owner.FindAsync();
            if (account == null)
            {
                Logger.Warn("Chitrio owner sign-in: this shop has no active administrator account.");
                return Fail("failed");
            }

            // Owner and manager keep the device signed in (30 days, the shop's normal cookie); a support session ends with the browser.
            await _signIn.SignInAsync(account, isPersistent: link.Role != "support");
            await Services.EventPublisher.PublishAsync(new CustomerSignedInEvent { Customer = account });
            Logger.Info($"Chitrio owner sign-in: {link.Role} {link.Subject} signed in as customer {account.Id} (link {link.Jti[..Math.Min(6, link.Jti.Length)]}).");
            return Redirect(link.Target == "easy" && HasEasy ? "~/easy" : "~/admin");
        }
        finally
        {
            foreach (var k in keys.Values) k.Dispose();
        }
    }

    IActionResult Fail(string code)
    {
        TempData["ChitrioSsoError"] = code;
        return RedirectToAction(nameof(Go));
    }
}
