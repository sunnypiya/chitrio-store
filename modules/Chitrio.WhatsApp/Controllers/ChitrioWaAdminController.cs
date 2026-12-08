using Microsoft.Extensions.DependencyInjection;
using System.Net.Http;
using System.Text.Json;
using Chitrio.WhatsApp.Models;
using Chitrio.WhatsApp.Services;
using Chitrio.WhatsApp.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Data;
using Smartstore.Core.Security;
using Smartstore.Web.Controllers;
using Smartstore.Web.Modelling.Settings;

namespace Chitrio.WhatsApp.Controllers;

[Area("Admin")]
public class ChitrioWaAdminController : ModuleController
{
    private readonly SmartDbContext _db;
    private readonly ChitrioWaClient _client;
    private readonly WaEventService _events;

    public ChitrioWaAdminController(SmartDbContext db, ChitrioWaClient client, WaEventService events)
    {
        _db = db;
        _client = client;
        _events = events;
    }

    [LoadSetting, AuthorizeAdmin]
    public IActionResult Configure(ChitrioWaSettings settings)
    {
        var m = new ConfigurationModel
        {
            Enabled = settings.Enabled, OwnerPhone = settings.OwnerPhone, OwnerAlerts = settings.OwnerAlerts,
            OwnerLanguage = settings.OwnerLanguage ?? "hi", BuyerUpdates = settings.BuyerUpdates, OptInPreChecked = settings.OptInPreChecked,
            CartReminder = settings.CartReminder, CartFirstHours = settings.CartFirstHours, CartSecondHours = settings.CartSecondHours,
            CartCoupon = settings.CartCoupon, ApiBaseUrl = settings.ApiBaseUrl,
            AiReplies = settings.AiReplies, ShopHours = settings.ShopHours,
            ApiKeyMasked = Mask(settings.ApiKey), UsesAiKey = !settings.ApiKey.HasValue(),
        };
        var gate = HttpContext.RequestServices.GetRequiredService<ChPack>().Get();
        m.ForThisCountry = gate.WhatsAppOrder || gate.WhatsAppOptIn;
        m.HindiOk = gate.Hindi;
        m.Dial = gate.Dial.NullEmpty() ?? "+";
        if (!gate.Hindi) m.OwnerLanguage = "en";
        return View(m);
    }

    [HttpPost, SaveSetting, AuthorizeAdmin]
    public async Task<IActionResult> Configure(ConfigurationModel model, ChitrioWaSettings settings)
    {
        var gate = HttpContext.RequestServices.GetRequiredService<ChPack>().Get();
        if (!gate.WhatsAppOrder && !gate.WhatsAppOptIn) return RedirectToAction(nameof(Configure));
        if (!gate.Hindi) model.OwnerLanguage = "en";
        if (model.ApiBaseUrl.HasValue() && ChitrioWaClient.BaseUrlProblem(model.ApiBaseUrl) is { } p)
        {
            NotifyError(p);
            return RedirectToAction(nameof(Configure));
        }
        if (model.Enabled && !settings.Enabled) settings.ActiveSinceUtc = DateTime.UtcNow;   // never old orders
        settings.Enabled = model.Enabled;
        settings.OwnerPhone = model.OwnerPhone?.Trim();
        settings.OwnerAlerts = model.OwnerAlerts;
        settings.OwnerLanguage = model.OwnerLanguage == "en" ? "en" : "hi";
        settings.BuyerUpdates = model.BuyerUpdates;
        settings.OptInPreChecked = model.OptInPreChecked;
        settings.CartReminder = model.CartReminder;
        settings.CartFirstHours = Math.Clamp(model.CartFirstHours, 1, 12);
        settings.CartSecondHours = Math.Clamp(model.CartSecondHours, settings.CartFirstHours + 1, 72);
        settings.CartCoupon = model.CartCoupon?.Trim();
        settings.ApiBaseUrl = model.ApiBaseUrl?.Trim().TrimEnd('/');
        string hours = (model.ShopHours ?? "").Trim();
        if (model.AiReplies != settings.AiReplies || hours != (settings.ShopHours ?? ""))
        {
            // Switched on / off or the hours changed: the next run looks at the catalogue again and asks Chitrio afresh.
            await HttpContext.RequestServices.GetRequiredService<WaCatalogService>()
                .ResetAsync(Services.StoreContext.CurrentStore.Id, forgetLastPush: !model.AiReplies, HttpContext.RequestAborted);
        }
        settings.AiReplies = model.AiReplies;
        settings.ShopHours = hours.Length > 300 ? hours[..300] : hours;
        if (model.ApiKey.HasValue()) settings.ApiKey = model.ApiKey.Trim();
        if (!settings.LinkSecret.HasValue()) settings.LinkSecret = WaLinks.NewSecret();
        ModelState.Clear();
        return RedirectToAction(nameof(Configure));
    }

    /// <summary>Chitrio says whether WhatsApp is on for this shop and whether it is still in test (dry-run) mode.</summary>
    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> TestConnection()
    {
        var s = await Services.SettingFactory.LoadSettingsAsync<ChitrioWaSettings>(Services.StoreContext.CurrentStore.Id);
        var r = await _client.SendAsync(s, Services.StoreContext.CurrentStore.Id, HttpMethod.Get, "status", null, HttpContext.RequestAborted);
        if (!r.Ok) return Json(new { ok = false, message = r.Error });
        using var d = JsonDocument.Parse(r.Json);
        var root = d.RootElement;
        bool dry = root.TryGetProperty("dry_run", out var dr) && dr.ValueKind == JsonValueKind.True;
        string Str(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int Num(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        bool own = root.TryGetProperty("connected", out var c) && c.ValueKind == JsonValueKind.True;
        bool reconnect = root.TryGetProperty("needs_reconnect", out var nr) && nr.ValueKind == JsonValueKind.True;
        // Own number (Chitrio 2026-12-05): messages go from the SHOP's own WhatsApp Business number, billed by Meta to the shop.
        string number = own
            ? $"Your WhatsApp number {Str("number")} is connected. Templates approved: {Num("templates_approved")}, waiting: {Num("templates_pending")}, rejected: {Num("templates_rejected")}."
            : reconnect ? "Your WhatsApp number needs to be connected again."
            : "No WhatsApp number of your own is connected yet: nothing is sent on WhatsApp (you still get the order email).";
        string mode = dry ? " Test mode: messages are prepared but not sent yet." : "";
        string connectUrl = Str("connect_url");
        return Json(new
        {
            ok = true, message = "Chitrio connected. " + number + mode, own_number = own, needs_reconnect = reconnect, sender = Str("sender"),
            connect_url = connectUrl != null && connectUrl.StartsWith("https://", StringComparison.Ordinal) ? connectUrl : null,
        });
    }

    /// <summary>The latest order as an OWNER alert only (buyer never messaged from here), so the owner sees exactly what arrives.</summary>
    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> SendTest()
    {
        var store = Services.StoreContext.CurrentStore;
        var s = await Services.SettingFactory.LoadSettingsAsync<ChitrioWaSettings>(store.Id);
        if (!s.LinkSecret.HasValue()) return Json(new { ok = false, message = "Save the settings once first." });
        var o = await _db.Orders.Include(x => x.OrderItems).ThenInclude(x => x.Product).Include(x => x.BillingAddress)
            .Include(x => x.ShippingAddress).Include(x => x.Shipments)
            .Where(x => !x.Deleted && x.StoreId == store.Id).OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        if (o == null) return Json(new { ok = false, message = "No order yet. Place one test order first." });
        var body = JsonSerializer.SerializeToNode(await _events.OrderBodyAsync(o, store, s, null, false, true))!.AsObject();
        body["order"]!["ref"] = "test-" + DateTime.UtcNow.Ticks;   // a fresh ref: a test is never deduped away
        var r = await _client.SendAsync(s, store.Id, HttpMethod.Post, "order", body, HttpContext.RequestAborted);
        return Content(r.Ok ? r.Json : JsonSerializer.Serialize(new { ok = false, message = r.Error }), "application/json");
    }

    /// <summary>Run the 1-minute job now (admin only) and say what it reported.</summary>
    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> RunNow()
    {
        var s = await Services.SettingFactory.LoadSettingsAsync<ChitrioWaSettings>(Services.StoreContext.CurrentStore.Id);
        if (!s.Enabled) return Json(new { ok = false, message = "Switch it on and save first." });
        var r = await _events.RunAsync(s, HttpContext.RequestAborted, catalogNow: true);
        return Json(new { ok = r.Errors.Count == 0, placed = r.Placed, updates = r.Stages, carts = r.Carts, catalog = r.Catalog, errors = r.Errors.Take(5) });
    }

    private static string Mask(string key) => !key.HasValue() ? null : key.Length <= 12 ? "****" : key[..10] + "..." + key[^4..];
}
