using System.Text.Json;
using Chitrio.TryOn.Core;
using Chitrio.TryOn.Models;
using Chitrio.TryOn.Services;
using Chitrio.TryOn.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.ComponentModel;
using Smartstore.Core.Data;
using Smartstore.Core.Security;
using Smartstore.Web.Controllers;
using Smartstore.Web.Modelling.Settings;

namespace Chitrio.TryOn.Controllers;

/// <summary>Shop owner side: settings page, connection test, and the per-product "Customer try" pick on the product page.</summary>
[Area("Admin")]
public class LookAdminController : ModuleController
{
    private readonly SmartDbContext _db;
    private readonly LookClient _client;

    public LookAdminController(SmartDbContext db, LookClient client)
    {
        _db = db;
        _client = client;
    }

    [LoadSetting, AuthorizeAdmin]
    public IActionResult Configure(TryOnSettings settings)
    {
        var model = MiniMapper.Map<TryOnSettings, ConfigurationModel>(settings);
        model.ApiKeyMasked = settings.ApiKey.HasValue() && settings.ApiKey.Length > 8 ? settings.ApiKey[..8] + "..." : null;
        model.ApiKey = null;
        return View(model);
    }

    [HttpPost, SaveSetting, AuthorizeAdmin]
    public IActionResult Configure(ConfigurationModel model, TryOnSettings settings)
    {
        if (model.ApiBaseUrl.HasValue() && LookClient.BaseUrlProblem(model.ApiBaseUrl) is { } problem)
        {
            NotifyError(problem);
            return RedirectToAction(nameof(Configure));
        }
        settings.Enabled = model.Enabled;
        settings.TryOnEnabled = model.TryOnEnabled;
        settings.RoomEnabled = model.RoomEnabled;
        settings.ApiBaseUrl = model.ApiBaseUrl?.Trim().TrimEnd('/');
        if (model.ApiKey.HasValue()) settings.ApiKey = model.ApiKey.Trim();
        settings.TryOnCategoryIds = string.Join(",", LookCore.Ids(model.TryOnCategoryIds));
        settings.RoomCategoryIds = string.Join(",", LookCore.Ids(model.RoomCategoryIds));
        settings.MaxPerIpPerDay = Math.Clamp(model.MaxPerIpPerDay, 0, 50);
        ModelState.Clear();
        return RedirectToAction(nameof(Configure));
    }

    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> TestConnection()
    {
        var r = await _client.StatusAsync(Services.StoreContext.CurrentStore.Id, HttpContext.RequestAborted);
        if (r.Ok)
        {
            return Json(new { ok = true, message = "Connected. Your store plan includes free shopper pictures every month; after that each picture uses credits from your Chitrio account. A picture that is not made is not charged." });
        }
        return Json(new { ok = false, message = r.Status == 404 ? "Connected, but this option is not switched on for your Chitrio account yet." : "Could not connect. Check the API URL and key (or the Chitrio AI module settings)." });
    }

    /// <summary>The per-product pick: auto | tryon | room | off, and for room: auto | floor | wall | table.</summary>
    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> SaveProductMode(int productId, string mode, string placement)
    {
        var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == productId);
        if (p == null) return NotFound();
        mode = mode is "tryon" or "room" or "off" ? mode : "auto";
        placement = placement is "floor" or "wall" or "table" ? placement : "";
        p.GenericAttributes.Set(LookCore.ProductModeKey, mode == "auto" ? null : mode);
        p.GenericAttributes.Set(LookCore.ProductModeKey + ".Placement", placement.Length == 0 ? null : placement);
        await _db.SaveChangesAsync();
        return Json(new { ok = true });
    }
}
