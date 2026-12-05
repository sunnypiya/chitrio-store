using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Chitrio.Razorpay.Settings;

namespace Chitrio.Razorpay.Services;

/// <summary>Minimal Razorpay REST client (orders, capture, refund). Basic auth with the shop's own keys.</summary>
public class RazorpayClient
{
    public const string HttpClientName = "Razorpay";
    private readonly IHttpClientFactory _httpClientFactory;

    public RazorpayClient(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public static bool IsConfigured(RazorpaySettings s)
        => !string.IsNullOrWhiteSpace(s?.KeyId) && !string.IsNullOrWhiteSpace(s?.KeySecret);

    private HttpClient Create(RazorpaySettings s)
    {
        var c = _httpClientFactory.CreateClient(HttpClientName);
        c.BaseAddress = new Uri("https://api.razorpay.com/v1/");
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(s.KeyId.Trim() + ":" + s.KeySecret.Trim())));
        return c;
    }

    private static async Task<JsonDocument> SendAsync(HttpClient c, string path, object body)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await c.PostAsync(path, content);
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            string msg = json;
            try { msg = JsonDocument.Parse(json).RootElement.GetProperty("error").GetProperty("description").GetString(); } catch { }
            throw new RazorpayException($"Razorpay {path} failed ({(int)res.StatusCode}): {msg}");
        }
        return JsonDocument.Parse(json);
    }

    /// <summary>POST /v1/orders. Returns the Razorpay order id (order_xxx).</summary>
    public async Task<string> CreateOrderAsync(RazorpaySettings s, long amountPaise, string receipt, string orderGuid)
    {
        using var c = Create(s);
        using var doc = await SendAsync(c, "orders", new Dictionary<string, object>
        {
            ["amount"] = amountPaise,
            ["currency"] = "INR",
            ["receipt"] = receipt.Truncate(40),
            ["payment_capture"] = s.AutoCapture ? 1 : 0,
            ["notes"] = new Dictionary<string, string> { ["order_guid"] = orderGuid }
        });
        return doc.RootElement.GetProperty("id").GetString();
    }

    /// <summary>GET /v1/orders?count=1: cheapest call that proves the keys work. Returns null when OK, else the error.</summary>
    public async Task<string> TestKeysAsync(RazorpaySettings s)
    {
        try
        {
            using var c = Create(s);
            using var res = await c.GetAsync("orders?count=1");
            if (res.IsSuccessStatusCode) return null;
            var json = await res.Content.ReadAsStringAsync();
            try { return JsonDocument.Parse(json).RootElement.GetProperty("error").GetProperty("description").GetString(); } catch { return $"HTTP {(int)res.StatusCode}"; }
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>POST /v1/payments/{id}/capture</summary>
    public async Task<string> CaptureAsync(RazorpaySettings s, string paymentId, long amountPaise)
    {
        using var c = Create(s);
        using var doc = await SendAsync(c, $"payments/{paymentId}/capture", new { amount = amountPaise, currency = "INR" });
        return doc.RootElement.GetProperty("status").GetString();
    }

    /// <summary>POST /v1/payments/{id}/refund. amountPaise null = full refund. Returns refund id (rfnd_xxx).</summary>
    public async Task<string> RefundAsync(RazorpaySettings s, string paymentId, long? amountPaise)
    {
        using var c = Create(s);
        object body = amountPaise.HasValue ? new { amount = amountPaise.Value } : new { };
        using var doc = await SendAsync(c, $"payments/{paymentId}/refund", body);
        return doc.RootElement.GetProperty("id").GetString();
    }
}

public class RazorpayException : Exception
{
    public RazorpayException(string message) : base(message) { }
}
