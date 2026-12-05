using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using Chitrio.WhatsApp.Settings;
using Smartstore.Core.Configuration;

namespace Chitrio.WhatsApp.Services;

/// <summary>The answer of one Chitrio call: HTTP status and the JSON body.</summary>
public sealed record WaResult(int Status, string Json)
{
    public bool Ok => Status is >= 200 and < 300;

    public string Error
    {
        get
        {
            try
            {
                using var d = JsonDocument.Parse(Json);
                if (d.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) return e.GetString();
            }
            catch { }
            return Status == 0 ? "Chitrio se connect nahi ho paya." : $"Chitrio error ({Status}).";
        }
    }

    /// <summary>
    /// The shop has no WhatsApp number of its own connected (or the owner's number IS the shop's number): Chitrio sent the
    /// owner nothing and returned a free wa.me link (owner -> buyer, order confirmation). Null when there is none.
    /// </summary>
    public string OwnerFallbackLink
    {
        get
        {
            try
            {
                using var d = JsonDocument.Parse(Json);
                if (!d.RootElement.TryGetProperty("messages", out var ms) || ms.ValueKind != JsonValueKind.Array) return null;
                foreach (var m in ms.EnumerateArray())
                    if (m.TryGetProperty("Who", out var w) || m.TryGetProperty("who", out w))
                        if (w.GetString() == "owner" && (m.TryGetProperty("WaLink", out var l) || m.TryGetProperty("waLink", out l)) && l.ValueKind == JsonValueKind.String)
                        {
                            var link = l.GetString();
                            return link != null && link.StartsWith("https://wa.me/", StringComparison.Ordinal) ? link : null;
                        }
            }
            catch { }
            return null;
        }
    }

    /// <summary>Chitrio asked to try again later (quiet hours for a cart reminder).</summary>
    public bool RetryLater
    {
        get
        {
            try { using var d = JsonDocument.Parse(Json); return d.RootElement.TryGetProperty("retry_later", out var r) && r.ValueKind == JsonValueKind.True; }
            catch { return false; }
        }
    }
}

/// <summary>
/// HTTPS client for /api/StoreWa on the shop's Chitrio account. Pure pass-through of store events: who gets which message,
/// the WhatsApp templates and the sending all live in Chitrio. The API key goes only to the configured Chitrio host.
/// </summary>
public class ChitrioWaClient
{
    public const string HttpClientName = "ChitrioWA";
    private readonly IHttpClientFactory _http;
    private readonly ISettingService _settingService;
    private readonly ILogger<ChitrioWaClient> _logger;

    public ChitrioWaClient(IHttpClientFactory http, ISettingService settingService, ILogger<ChitrioWaClient> logger)
    {
        _http = http;
        _settingService = settingService;
        _logger = logger;
    }

    /// <summary>The module's own URL + key, else the Chitrio AI module's (same Chitrio account, one key to paste).</summary>
    public async Task<(string BaseUrl, string Key)> ResolveAsync(ChitrioWaSettings s, int storeId)
    {
        string url = s.ApiBaseUrl.NullEmpty() ?? await _settingService.GetSettingByKeyAsync<string>("ChitrioAiSettings.ApiBaseUrl", null, storeId, true);
        string key = s.ApiKey.NullEmpty() ?? await _settingService.GetSettingByKeyAsync<string>("ChitrioAiSettings.ApiKey", null, storeId, true);
        return ((url.NullEmpty() ?? "https://chitrio.com").Trim().TrimEnd('/'), key?.Trim());
    }

    /// <summary>https only (plain http allowed for localhost development). Null = fine.</summary>
    public static string BaseUrlProblem(string url)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u)) return "API URL sahi nahi hai.";
        if (u.Scheme == Uri.UriSchemeHttps) return null;
        if (u.Scheme == Uri.UriSchemeHttp && (u.IsLoopback || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))) return null;
        return "API URL https:// se shuru hona chahiye.";
    }

    public async Task<WaResult> SendAsync(ChitrioWaSettings s, int storeId, HttpMethod method, string path, object body, CancellationToken ct = default)
    {
        var (baseUrl, key) = await ResolveAsync(s, storeId);
        if (BaseUrlProblem(baseUrl) is { } p) return new WaResult(0, JsonSerializer.Serialize(new { error = p }));
        if (!key.HasValue()) return new WaResult(0, JsonSerializer.Serialize(new { error = "Chitrio API key nahi mili. Chitrio AI ya Chitrio WhatsApp settings me key daalein." }));
        using var msg = new HttpRequestMessage(method, baseUrl + "/api/StoreWa/" + path);
        msg.Headers.Add("X-Api-Key", key);
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body != null) msg.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        try
        {
            using var resp = await _http.CreateClient(HttpClientName).SendAsync(msg, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (json.Length == 0 || json[0] is not ('{' or '[')) json = JsonSerializer.Serialize(new { error = $"Chitrio error ({(int)resp.StatusCode})." });
            return new WaResult((int)resp.StatusCode, json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Chitrio WhatsApp call {Path} failed.", path);
            return new WaResult(0, JsonSerializer.Serialize(new { error = "Chitrio se connect nahi ho paya." }));
        }
    }
}
