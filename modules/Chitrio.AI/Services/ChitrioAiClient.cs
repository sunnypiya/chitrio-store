using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using Chitrio.AI.Settings;

namespace Chitrio.AI.Services;

/// <summary>The answer of one Chitrio call: HTTP status and the JSON body (or a plain error for network failures).</summary>
public sealed record ChitrioResult(int Status, string Json)
{
    public bool Ok => Status is >= 200 and < 300;

    public string Error
    {
        get
        {
            try
            {
                using var d = JsonDocument.Parse(Json);
                if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String)
                    return e.GetString();
            }
            catch { }
            return Status == 0 ? "Chitrio se connect nahi ho paya. Internet ya API URL check karein." : $"Chitrio error ({Status}).";
        }
    }

    public static ChitrioResult Fail(string message) => new(0, JsonSerializer.Serialize(new { error = message }));
}

/// <summary>
/// HTTPS client for the shop's Chitrio account (/api/StoreAi). Pure pass-through: no AI and no secrets beyond the
/// shop's own API key, which is sent only to the configured Chitrio host (redirects are followed WITHOUT the key).
/// </summary>
public class ChitrioAiClient
{
    public const string HttpClientName = "ChitrioAI";
    public const long MaxVideoBytes = 200L * 1024 * 1024;

    private readonly IHttpClientFactory _http;
    private readonly ChitrioAiSettings _settings;
    private readonly ILogger<ChitrioAiClient> _logger;

    public ChitrioAiClient(IHttpClientFactory http, ChitrioAiSettings settings, ILogger<ChitrioAiClient> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public bool Configured => BaseUrlProblem(_settings.ApiBaseUrl) == null && _settings.ApiKey.HasValue();

    /// <summary>https only (plain http allowed for localhost development). Null = fine.</summary>
    public static string BaseUrlProblem(string url)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u)) return "API URL sahi nahi hai.";
        if (u.Scheme == Uri.UriSchemeHttps) return null;
        if (u.Scheme == Uri.UriSchemeHttp && (u.IsLoopback || u.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))) return null;
        return "API URL https:// se shuru hona chahiye.";
    }

    private string Url(string path) => _settings.ApiBaseUrl.Trim().TrimEnd('/') + "/api/StoreAi/" + path;

    private HttpRequestMessage Request(HttpMethod method, string path, HttpContent content = null)
    {
        var msg = new HttpRequestMessage(method, Url(path)) { Content = content };
        msg.Headers.Add("X-Api-Key", _settings.ApiKey.Trim());
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return msg;
    }

    private async Task<ChitrioResult> SendAsync(HttpRequestMessage msg, CancellationToken ct)
    {
        if (!Configured) return ChitrioResult.Fail("Pehle Chitrio AI settings me API URL aur API key daalein.");
        try
        {
            using var resp = await _http.CreateClient(HttpClientName).SendAsync(msg, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (body.Length == 0 || body[0] is not ('{' or '[')) body = JsonSerializer.Serialize(new { error = resp.IsSuccessStatusCode ? "Empty answer." : $"Chitrio error ({(int)resp.StatusCode})." });
            return new ChitrioResult((int)resp.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Chitrio AI call {Path} failed.", msg.RequestUri?.AbsolutePath);
            return ChitrioResult.Fail("Chitrio se connect nahi ho paya. Thodi der baad try karein.");
        }
        finally { msg.Dispose(); }
    }

    private static StringContent Json(object o) => new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");

    public Task<ChitrioResult> StatusAsync(CancellationToken ct = default) => SendAsync(Request(HttpMethod.Get, "status"), ct);

    public Task<ChitrioResult> ProductFromPhotoAsync(byte[] photo, string fileName, string hint, CancellationToken ct = default)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(photo);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "photo", SafeName(fileName, "photo.jpg"));
        if (hint.HasValue()) form.Add(new StringContent(hint), "hint");
        return SendAsync(Request(HttpMethod.Post, "product-from-photo", form), ct);
    }

    public Task<ChitrioResult> ProductTextAsync(string name, string notes, string category, string price, string current, string storeName, CancellationToken ct = default) =>
        SendAsync(Request(HttpMethod.Post, "product-text", Json(new
        {
            name, notes, category, price, current_description = current, store_name = storeName,
        })), ct);

    public sealed record VideoAsk(string Title, string Description, string Price, string StoreName, int LengthSec, string Language, string Aspect);

    public Task<ChitrioResult> QuoteVideoAsync(VideoAsk a, CancellationToken ct = default) =>
        SendAsync(Request(HttpMethod.Post, "product-video/quote", Json(new
        {
            title = a.Title, description = a.Description, price = a.Price, store_name = a.StoreName,
            length_sec = a.LengthSec, language = a.Language, aspect = a.Aspect,
        })), ct);

    public Task<ChitrioResult> StartVideoAsync(VideoAsk a, byte[] photo, string photoName, int confirmCredits, CancellationToken ct = default)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(a.Title ?? ""), "title" },
            { new StringContent(a.Description ?? ""), "description" },
            { new StringContent(a.Price ?? ""), "price" },
            { new StringContent(a.StoreName ?? ""), "store_name" },
            { new StringContent(a.LengthSec.ToString(System.Globalization.CultureInfo.InvariantCulture)), "length_sec" },
            { new StringContent(a.Language ?? "hi"), "language" },
            { new StringContent(a.Aspect ?? "9:16"), "aspect" },
            { new StringContent(confirmCredits.ToString(System.Globalization.CultureInfo.InvariantCulture)), "confirm_credits" },
        };
        var file = new ByteArrayContent(photo);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "images", SafeName(photoName, "product.jpg"));
        return SendAsync(Request(HttpMethod.Post, "product-video", form), ct);
    }

    public Task<ChitrioResult> VideoStatusAsync(string jobId, CancellationToken ct = default) =>
        SendAsync(Request(HttpMethod.Get, "product-video/" + Uri.EscapeDataString(jobId ?? "")), ct);

    /// <summary>The finished mp4 into <paramref name="target"/>. The key goes to the Chitrio host only; a redirect to
    /// storage is followed without it. Null = done, else the error.</summary>
    public async Task<string> DownloadVideoAsync(string jobId, Stream target, CancellationToken ct = default)
    {
        if (!Configured) return "Not configured.";
        var client = _http.CreateClient(HttpClientName);
        try
        {
            using var first = await client.SendAsync(Request(HttpMethod.Get, "product-video/" + Uri.EscapeDataString(jobId) + "/download"), HttpCompletionOption.ResponseHeadersRead, ct);
            HttpResponseMessage resp = first;
            HttpResponseMessage redirected = null;
            try
            {
                for (int hop = 0; (int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location != null; hop++)
                {
                    if (hop >= 3) return "Too many redirects.";
                    var loc = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(resp.RequestMessage!.RequestUri!, resp.Headers.Location);
                    if (loc.Scheme != Uri.UriSchemeHttps) return "Insecure video link.";
                    redirected?.Dispose();
                    redirected = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, loc), HttpCompletionOption.ResponseHeadersRead, ct);
                    resp = redirected;
                }
                if (!resp.IsSuccessStatusCode) return $"Download failed ({(int)resp.StatusCode}).";
                if (resp.Content.Headers.ContentLength > MaxVideoBytes) return "Video too big.";
                await using var s = await resp.Content.ReadAsStreamAsync(ct);
                var buf = new byte[81920];
                long total = 0; int n;
                while ((n = await s.ReadAsync(buf, ct)) > 0)
                {
                    total += n;
                    if (total > MaxVideoBytes) return "Video too big.";
                    await target.WriteAsync(buf.AsMemory(0, n), ct);
                }
                return total > 0 ? null : "Empty video.";
            }
            finally { redirected?.Dispose(); }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Chitrio AI video download failed for job {Job}.", jobId);
            return "Download failed.";
        }
    }

    private static string SafeName(string name, string fallback)
    {
        var n = Path.GetFileName(name ?? "");
        n = new string(n.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
        return n.Length is > 0 and < 80 ? n : fallback;
    }
}
