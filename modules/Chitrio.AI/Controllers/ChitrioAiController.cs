using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Chitrio.AI.Models;
using Chitrio.AI.Services;
using Chitrio.AI.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.ComponentModel;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Data;
using Smartstore.Core.Localization;
using Smartstore.Core.Security;
using Smartstore.Web.Controllers;
using Smartstore.Web.Modelling.Settings;

namespace Chitrio.AI.Controllers;

/// <summary>
/// Admin side of the two buttons. Every call is a thin proxy to the shop's Chitrio account; the owner reviews and saves
/// the product form himself (nothing is published from here). A finished video is attached to the product's media,
/// which the storefront gallery already plays.
/// </summary>
[Area("Admin")]
public class ChitrioAiController : ModuleController
{
    private const long MaxPhotoBytes = 8L * 1024 * 1024;

    private readonly SmartDbContext _db;
    private readonly ChitrioAiClient _client;
    private readonly ChitrioVideoService _video;

    public ChitrioAiController(SmartDbContext db, ChitrioAiClient client, ChitrioVideoService video)
    {
        _db = db;
        _client = client;
        _video = video;
    }

    // ------------------------------------------------------------------------------------------ settings --

    [LoadSetting, AuthorizeAdmin]
    public async Task<IActionResult> Configure(ChitrioAiSettings settings, [FromServices] Smartstore.Scheduling.ITaskStore taskStore)
    {
        try { await Module.EnsureTaskAsync(taskStore); } catch { /* the settings page must always open */ }
        var model = MiniMapper.Map<ChitrioAiSettings, ConfigurationModel>(settings);
        model.ApiKeyMasked = Mask(settings.ApiKey);
        model.ApiKey = null;
        return View(model);
    }

    [HttpPost, SaveSetting, AuthorizeAdmin]
    public IActionResult Configure(ConfigurationModel model, ChitrioAiSettings settings)
    {
        var problem = ChitrioAiClient.BaseUrlProblem(model.ApiBaseUrl);
        if (problem != null)
        {
            NotifyError(problem);
            return RedirectToAction(nameof(Configure));
        }
        settings.ApiBaseUrl = model.ApiBaseUrl.Trim().TrimEnd('/');
        if (model.ApiKey.HasValue()) settings.ApiKey = model.ApiKey.Trim();
        settings.DefaultLanguage = model.DefaultLanguage is "en" or "hinglish" ? model.DefaultLanguage : "hi";
        settings.DefaultAspect = "9:16";
        settings.DefaultLengthSec = Math.Clamp(model.DefaultLengthSec, 15, 30);
        settings.MonthlyPackEnabled = model.MonthlyPackEnabled;
        settings.MonthlyPackCount = Math.Clamp(model.MonthlyPackCount, 1, 8);
        settings.MonthlyPackMaxCredits = Math.Clamp(model.MonthlyPackMaxCredits, 0, 10000);
        ModelState.Clear();
        return RedirectToAction(nameof(Configure));
    }

    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> TestConnection()
    {
        var r = await _client.StatusAsync(HttpContext.RequestAborted);
        return Json(new { ok = r.Ok, message = r.Ok ? "Connected. Chitrio AI is on for this shop." : r.Error });
    }

    // ------------------------------------------------------------------------------------------ photo se product --

    /// <summary>Balance + the photo price, shown before the owner spends anything.</summary>
    [HttpGet, Permission(Permissions.Catalog.Product.Read)]
    public async Task<IActionResult> Info()
    {
        if (!_client.Configured) return Json(new { configured = false, configureUrl = Url.Action(nameof(Configure)) });
        var r = await _client.StatusAsync(HttpContext.RequestAborted);
        if (!r.Ok) return Json(new { configured = true, ok = false, error = r.Error });
        using var d = JsonDocument.Parse(r.Json);
        var root = d.RootElement;
        int photoCredits = root.TryGetProperty("photo_credits", out var pc) && pc.ValueKind == JsonValueKind.Number ? pc.GetInt32() : 0;
        int balance = root.TryGetProperty("account", out var acc) && acc.TryGetProperty("credits", out var cr) && cr.ValueKind == JsonValueKind.Number ? cr.GetInt32() : 0;
        return Json(new { configured = true, ok = true, photoCredits, balance });
    }

    [HttpPost, Permission(Permissions.Catalog.Product.Update)]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> Photo(IFormFile photo, string hint)
    {
        if (photo == null || photo.Length == 0) return Problem("Product ki photo chunein.");
        if (photo.Length > MaxPhotoBytes) return Problem("Photo bahut badi hai (8 MB tak).");
        byte[] bytes;
        await using (var s = photo.OpenReadStream())
        using (var ms = new MemoryStream())
        {
            await s.CopyToAsync(ms, HttpContext.RequestAborted);
            bytes = ms.ToArray();
        }
        var r = await _client.ProductFromPhotoAsync(bytes, photo.FileName, (hint ?? "").Trim().Truncate(300), HttpContext.RequestAborted);
        if (!r.Ok) return Problem(r.Error, r.Status);
        int? hindi = !(HttpContext.RequestServices.GetService(typeof(ChPack)) as ChPack).Get().Hindi ? null
            : await _db.Languages.AsNoTracking().Where(l => l.LanguageCulture.StartsWith("hi")).Select(l => (int?)l.Id).FirstOrDefaultAsync();
        return Content("{\"ok\":true,\"hindiLanguageId\":" + (hindi?.ToString() ?? "null") + ",\"draft\":" + r.Json + "}", "application/json");
    }

    // ------------------------------------------------------------------------------------------ description likho --

    /// <summary>EN + HI title and descriptions from the product's own facts (free on the Chitrio side). Fills the form only.</summary>
    [HttpPost, Permission(Permissions.Catalog.Product.Update)]
    public async Task<IActionResult> Text(int productId, string name, string notes)
    {
        string category = null, price = null, current = null;
        if (productId > 0)
        {
            var p = await _db.Products.FindByIdAsync(productId, false);
            if (p == null) return Problem("Product nahi mila.", 404);
            name = name.HasValue() ? name : p.Name;
            price = p.Price > 0 ? p.Price.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : null;
            current = p.ShortDescription.HasValue() ? p.ShortDescription + " " + StripHtml(p.FullDescription) : StripHtml(p.FullDescription);
            category = await _db.ProductCategories.AsNoTracking().Where(x => x.ProductId == productId).OrderBy(x => x.DisplayOrder)
                .Select(x => x.Category.Name).FirstOrDefaultAsync();
        }
        if (!(name ?? "").Trim().HasValue()) return Problem("Pehle product ka naam likhein.");
        var r = await _client.ProductTextAsync(name.Trim().Truncate(160), (notes ?? "").Trim().Truncate(600), category, price,
            (current ?? "").Truncate(2000), Services.StoreContext.CurrentStore.Name, HttpContext.RequestAborted);
        if (!r.Ok) return Problem(r.Error, r.Status);
        int? hindi = !(HttpContext.RequestServices.GetService(typeof(ChPack)) as ChPack).Get().Hindi ? null
            : await _db.Languages.AsNoTracking().Where(l => l.LanguageCulture.StartsWith("hi")).Select(l => (int?)l.Id).FirstOrDefaultAsync();
        return Content("{\"ok\":true,\"hindiLanguageId\":" + (hindi?.ToString() ?? "null") + ",\"draft\":" + r.Json + "}", "application/json");
    }

    // ------------------------------------------------------------------------------------------ video banao --

    [HttpPost, Permission(Permissions.Catalog.Product.Update)]
    public async Task<IActionResult> VideoQuote(int productId, int lengthSec, string language)
    {
        var p = await _db.Products.FindByIdAsync(productId, false);
        if (p == null) return Problem("Product nahi mila.", 404);
        var ask = await _video.AskForAsync(p, lengthSec, language);
        var r = await _client.QuoteVideoAsync(ask, HttpContext.RequestAborted);
        return r.Ok ? Content(r.Json, "application/json") : Problem(r.Error, r.Status);
    }

    [HttpPost, Permission(Permissions.Catalog.Product.Update)]
    public async Task<IActionResult> VideoStart(int productId, int lengthSec, string language, int confirmCredits)
    {
        var p = await _db.Products.FindByIdAsync(productId, true);
        if (p == null) return Problem("Product nahi mila.", 404);
        if (ChitrioVideoService.Running(p)) return Problem("Is product ka video pehle se ban raha hai.", 409);
        var (photo, photoName, err) = await _video.FirstPhotoAsync(productId, HttpContext.RequestAborted);
        if (err != null) return Problem(err);
        var ask = await _video.AskForAsync(p, lengthSec, language);
        var (r, jobId) = await _video.StartAsync(p, ask, photo, photoName, confirmCredits, HttpContext.RequestAborted);
        if (!r.Ok) return Content(WithError(r), "application/json");   // 402 / 409 carry the new price: the dialog shows it
        if (jobId == null) return Problem("Video shuru nahi ho paya.");
        return Json(new { ok = true, jobId });
    }

    [HttpGet, Permission(Permissions.Catalog.Product.Read)]
    public async Task<IActionResult> VideoStatus(int productId)
    {
        var p = await _db.Products.FindByIdAsync(productId, true);
        if (p == null) return Problem("Product nahi mila.", 404);
        var poll = await _video.PollAsync(p, HttpContext.RequestAborted);
        return poll.Status switch
        {
            "none" => Json(new { status = "none", lastVideo = poll.Video }),
            "done" => Json(new { status = "done", progressPct = 100, video = poll.Video }),
            "failed" or "cancelled" => Json(new { status = poll.Status, error = poll.Error }),
            "error" => Problem(poll.Error, poll.HttpStatus),
            _ => Json(new { status = poll.Status, progressPct = poll.ProgressPct }),
        };
    }

    // ------------------------------------------------------------------------------------------ monthly pack --

    /// <summary>What the pack would pick this month (nothing is made).</summary>
    [HttpGet, AuthorizeAdmin]
    public async Task<IActionResult> PackPreview()
    {
        var s = await Services.SettingFactory.LoadSettingsAsync<ChitrioAiSettings>(Services.StoreContext.CurrentStore.Id);
        var picks = await _video.PickAsync(Math.Clamp(s.MonthlyPackCount, 1, 8), HttpContext.RequestAborted);
        return Json(new { ok = true, picks = picks.Select(x => new { x.ProductId, x.Name, x.Sold }) });
    }

    // ------------------------------------------------------------------------------------------ helpers --

    private static string WithError(ChitrioResult r)
    {
        // Keep Chitrio's own body (credits / balance) and make sure it says ok=false.
        try
        {
            var o = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(r.Json) ?? new();
            var outp = new Dictionary<string, object> { ["ok"] = false, ["status"] = r.Status, ["error"] = r.Error };
            foreach (var k in new[] { "credits", "balance" }) if (o.TryGetValue(k, out var v)) outp[k] = v;
            return JsonSerializer.Serialize(outp);
        }
        catch { return JsonSerializer.Serialize(new { ok = false, status = r.Status, error = r.Error }); }
    }

    private JsonResult Problem(string message, int status = 400)
    {
        Response.StatusCode = status is >= 400 and < 600 ? status : 502;
        return Json(new { ok = false, error = message });
    }

    private static string StripHtml(string html) =>
        System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html ?? "", "<[^>]+>", " "), @"\s+", " ")).Trim();


    private static string Mask(string key) =>
        !key.HasValue() ? null : key.Length <= 12 ? "****" : key[..10] + "..." + key[^4..];
}
