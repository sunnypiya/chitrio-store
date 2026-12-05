using System.IO;
using System.Text.Json;
using Chitrio.TryOn.Core;
using Chitrio.TryOn.Services;
using Chitrio.TryOn.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Smartstore.Web.Controllers;

namespace Chitrio.TryOn.Controllers;

/// <summary>
/// The shopper side. Every call is a thin proxy to the shop's Chitrio account; the shopper's photo is read into memory,
/// forwarded and dropped (never saved in the store, never shown to the shop owner). Only the visitor who started a look can
/// see or delete its result.
///   POST chitrio-look/start          form: productId, token, photo   -> { id } or { code, error }
///   GET  chitrio-look/status/{id}                                    -> { status, image? } or { code, error }
///   POST chitrio-look/delete/{id}                                    -> { deleted }
/// </summary>
public class LookController : PublicController
{
    private const long MaxPhotoBytes = 8L * 1024 * 1024;

    private readonly LookProducts _products;
    private readonly LookClient _client;

    public LookController(LookProducts products, LookClient client)
    {
        _products = products;
        _client = client;
    }

    private static IActionResult Code(int status, string code) => new JsonResult(new { code }) { StatusCode = status };

    [HttpPost, Route("chitrio-look/start"), ValidateAntiForgeryToken]
    [RequestSizeLimit(9_000_000), RequestFormLimits(MultipartBodyLengthLimit = 9_000_000)]
    public async Task<IActionResult> Start(int productId, string token, IFormFile photo)
    {
        int storeId = Services.StoreContext.CurrentStore.Id;
        var s = await Services.SettingFactory.LoadSettingsAsync<TryOnSettings>(storeId);
        if (!s.Enabled) return Code(404, "off");
        var visitor = Services.WorkContext.CurrentCustomer?.CustomerGuid ?? Guid.Empty;
        string secret = await _products.SecretAsync(s, storeId);
        if (visitor == Guid.Empty || !LookCore.CheckToken(secret, token, productId, visitor, DateTimeOffset.UtcNow))
            return Code(403, "expired");

        var info = await _products.GetAsync(productId, s);
        if (info == null || info.Mode == LookMode.None) return Code(404, "off");

        if (photo == null || photo.Length <= 0) return Code(400, "bad_image");
        if (photo.Length > MaxPhotoBytes) return Code(413, "too_big");
        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            await photo.CopyToAsync(ms, HttpContext.RequestAborted);
            if (ms.Length > MaxPhotoBytes) return Code(413, "too_big");
            bytes = ms.ToArray();
        }
        if (!IsImage(bytes)) return Code(415, "bad_image");

        string ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        string ipHash = LookCore.Hash(secret, "ip", ip);
        if (!LookCore.TryTakeIp(ipHash, s.MaxPerIpPerDay, DateTime.UtcNow)) return Code(429, "limit_shopper");

        var product = await _products.FirstPhotoAsync(productId);
        if (product == null) return Code(422, "bad_product");

        var r = await _client.StartAsync(storeId, new LookClient.StartAsk(
            info.Mode == LookMode.TryOn ? "tryon" : "room", bytes, product, info.Name, info.Placement,
            info.WidthCm, info.HeightCm, info.DepthCm, LookCore.Hash(secret, "visitor", visitor.ToString("N")), ipHash), HttpContext.RequestAborted);
        if (r.Status == 202 && TryRead(r.Json, "id") is { } id && LookCore.ValidLookId(id))
        {
            LookCore.Own(id, visitor, DateTime.UtcNow);
            return Json(new { id });
        }
        return Code(r.Status is >= 400 and < 600 ? r.Status : 503, TryRead(r.Json, "code") ?? "busy");
    }

    [HttpGet, Route("chitrio-look/status/{id}")]
    public async Task<IActionResult> Status(string id)
    {
        var visitor = Services.WorkContext.CurrentCustomer?.CustomerGuid ?? Guid.Empty;
        if (!LookCore.ValidLookId(id) || !LookCore.Owns(id, visitor, DateTime.UtcNow)) return Code(404, "gone");
        var r = await _client.GetAsync(Services.StoreContext.CurrentStore.Id, id, HttpContext.RequestAborted);
        Response.Headers.CacheControl = "private, no-store";
        if (r.Status != 200) return Code(r.Status is >= 400 and < 600 ? r.Status : 503, TryRead(r.Json, "code") ?? "busy");
        // Only the fields the page needs: never pass anything else from the API through.
        using var d = JsonDocument.Parse(r.Json);
        var e = d.RootElement;
        string Str(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return Json(new { status = Str("status"), code = Str("code"), image = Str("status") == "done" ? Str("image") : null });
    }

    [HttpPost, Route("chitrio-look/delete/{id}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(string id)
    {
        var visitor = Services.WorkContext.CurrentCustomer?.CustomerGuid ?? Guid.Empty;
        if (!LookCore.ValidLookId(id) || !LookCore.Owns(id, visitor, DateTime.UtcNow)) return Code(404, "gone");
        var r = await _client.DeleteAsync(Services.StoreContext.CurrentStore.Id, id, HttpContext.RequestAborted);
        return Json(new { deleted = r.Ok });
    }

    private static bool IsImage(byte[] b) =>
        (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        || (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
        || (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P');

    private static string TryRead(string json, string key)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            return d.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch { return null; }
    }
}
