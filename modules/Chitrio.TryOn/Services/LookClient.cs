using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using Chitrio.TryOn.Settings;
using Smartstore.Core.Configuration;

namespace Chitrio.TryOn.Services;

/// <summary>One Chitrio answer: HTTP status + JSON body (or a plain error for network failures).</summary>
public sealed record LookResult(int Status, string Json)
{
    public bool Ok => Status is >= 200 and < 300;
    public static LookResult Fail(string code) => new(0, JsonSerializer.Serialize(new { code, error = "network" }));
}

/// <summary>
/// HTTPS client for the shop's Chitrio account (/api/StoreAi/look). Pure pass-through: the shopper's photo goes to Chitrio
/// in memory and is never saved in the store. The API key is this module's own, or (blank) the one saved in the Chitrio AI
/// module, read as a setting so the two modules do not depend on each other's code.
/// </summary>
public class LookClient
{
    public const string HttpClientName = "ChitrioTryOn";

    private readonly IHttpClientFactory _http;
    private readonly TryOnSettings _settings;
    private readonly ISettingService _settingService;
    private readonly ILogger<LookClient> _logger;

    public LookClient(IHttpClientFactory http, TryOnSettings settings, ISettingService settingService, ILogger<LookClient> logger)
    {
        _http = http;
        _settings = settings;
        _settingService = settingService;
        _logger = logger;
    }

    private async Task<(string Url, string Key)> EndpointAsync(int storeId)
    {
        string url = _settings.ApiBaseUrl, key = _settings.ApiKey;
        if (!url.HasValue()) url = await _settingService.GetSettingByKeyAsync<string>("ChitrioAiSettings.ApiBaseUrl", null, storeId, true);
        if (!key.HasValue()) key = await _settingService.GetSettingByKeyAsync<string>("ChitrioAiSettings.ApiKey", null, storeId, true);
        return ((url ?? "").Trim().TrimEnd('/'), (key ?? "").Trim());
    }

    /// <summary>https only (plain http allowed for localhost development). Null = fine.</summary>
    public static string BaseUrlProblem(string url)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u)) return "API URL is not valid.";
        if (u.Scheme == Uri.UriSchemeHttps) return null;
        if (u.Scheme == Uri.UriSchemeHttp && (u.IsLoopback || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))) return null;
        return "API URL must start with https://";
    }

    public async Task<bool> ConfiguredAsync(int storeId)
    {
        var (url, key) = await EndpointAsync(storeId);
        return BaseUrlProblem(url) == null && key.Length > 0;
    }

    private async Task<LookResult> SendAsync(int storeId, HttpMethod method, string path, HttpContent content, CancellationToken ct)
    {
        var (url, key) = await EndpointAsync(storeId);
        if (BaseUrlProblem(url) != null || key.Length == 0) return LookResult.Fail("not_configured");
        using var msg = new HttpRequestMessage(method, url + "/api/StoreAi/look" + path) { Content = content };
        msg.Headers.Add("X-Api-Key", key);
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var resp = await _http.CreateClient(HttpClientName).SendAsync(msg, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (body.Length == 0 || body[0] != '{') body = JsonSerializer.Serialize(new { code = "busy", error = $"Chitrio error ({(int)resp.StatusCode})." });
            return new LookResult((int)resp.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning("Chitrio look call {Path} failed: {Type}.", path, ex.GetType().Name);
            return LookResult.Fail("busy");
        }
    }

    public Task<LookResult> StatusAsync(int storeId, CancellationToken ct = default) => SendAsync(storeId, HttpMethod.Get, "/status", null, ct);

    public sealed record StartAsk(string Mode, byte[] Photo, byte[] Product, string ProductTitle, string Placement,
        double WidthCm, double HeightCm, double DepthCm, string ShopperHash, string IpHash);

    public Task<LookResult> StartAsync(int storeId, StartAsk a, CancellationToken ct = default)
    {
        static string N(double v) => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        var form = new MultipartFormDataContent
        {
            { new StringContent(a.Mode), "mode" },
            { new StringContent(a.ProductTitle ?? ""), "product_title" },
            { new StringContent(a.Placement ?? ""), "placement" },
            { new StringContent(N(a.WidthCm)), "width_cm" },
            { new StringContent(N(a.HeightCm)), "height_cm" },
            { new StringContent(N(a.DepthCm)), "depth_cm" },
            { new StringContent(a.ShopperHash ?? ""), "shopper" },
            { new StringContent(a.IpHash ?? ""), "ip" },
        };
        var p = new ByteArrayContent(a.Photo);
        p.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(p, "photo", "photo.jpg");
        var q = new ByteArrayContent(a.Product);
        q.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(q, "product", "product.jpg");
        return SendAsync(storeId, HttpMethod.Post, "", form, ct);
    }

    public Task<LookResult> GetAsync(int storeId, string id, CancellationToken ct = default) =>
        SendAsync(storeId, HttpMethod.Get, "/" + Uri.EscapeDataString(id), null, ct);

    public Task<LookResult> DeleteAsync(int storeId, string id, CancellationToken ct = default) =>
        SendAsync(storeId, HttpMethod.Delete, "/" + Uri.EscapeDataString(id), null, ct);
}
