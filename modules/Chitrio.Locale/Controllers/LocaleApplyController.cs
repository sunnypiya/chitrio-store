using System.IO;
using System.Security.Cryptography;
using System.Text;
using Chitrio.Locale.Core;
using Chitrio.Locale.Services;
using Microsoft.AspNetCore.Mvc;
using Smartstore.Core.Identity;
using Smartstore.Engine;
using Smartstore.Web.Controllers;

namespace Chitrio.Locale.Controllers;

/// <summary>
/// POST /chitrio/locale/apply?token=..&amp;country=US&amp;demo=false : applies a country pack. Called by provision/box/apply_pack.sh.
/// The token is one-time: the box script writes it to App_Data/Tenants/Default/chitrio_locale_token.txt just before the call
/// and the file is deleted here. No token file = the endpoint does not exist (404).
/// </summary>
public class LocaleApplyController : SmartController
{
    public const string TokenFile = "chitrio_locale_token.txt";

    private readonly PackApplier _applier;
    private readonly IApplicationContext _app;

    public LocaleApplyController(PackApplier applier, IApplicationContext app)
    {
        _applier = applier;
        _app = app;
    }

    [HttpPost, Route("chitrio/locale/apply"), WebhookEndpoint, IgnoreAntiforgeryToken]
    public async Task<IActionResult> Apply(string token, string country, bool demo = false)
    {
        if (!TakeToken(token)) return NotFound();

        var pack = PackCatalog.Load(country, out var errors);
        if (pack == null) return BadRequest(new { ok = false, errors });

        try
        {
            var log = await _applier.ApplyAsync(pack, demo);
            return Json(new { ok = true, country = pack.Country, version = pack.Version, log });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Chitrio.Locale: apply {Country} failed", country);
            return StatusCode(500, new { ok = false, errors = new[] { ex.Message } });
        }
    }

    private bool TakeToken(string token)
    {
        if (token.IsEmpty() || token.Length < 24) return false;
        foreach (var path in new[] { Path.Combine(_app.TenantRoot.Root ?? "", TokenFile), Path.Combine(AppContext.BaseDirectory, "App_Data", "Tenants", "Default", TokenFile) })
        {
            try
            {
                if (!System.IO.File.Exists(path)) continue;
                var expected = System.IO.File.ReadAllText(path).Trim();
                System.IO.File.Delete(path);
                return expected.Length >= 24 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(token));
            }
            catch (Exception ex) { Logger.LogWarning(ex, "Chitrio.Locale: token file"); }
        }
        return false;
    }
}
