using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Chitrio.Commerce.Core;

/// <summary>
/// Minimal Shiprocket client (the shop's OWN Shiprocket account, API user email + password).
/// Covers: login (token, 10 days), pincode serviceability + rate, create order, assign AWB, pickup, label, tracking.
/// Pure .NET (HttpClient + System.Text.Json) so it is unit tested with a fake handler.
/// </summary>
public class ShiprocketApi
{
    public const string BaseUrl = "https://apiv2.shiprocket.in/v1/external/";
    static readonly ConcurrentDictionary<string, (string Token, DateTime ExpiresUtc)> Tokens = new();

    private readonly HttpClient _http;
    private readonly string _email;
    private readonly string _password;
    private readonly Func<DateTime> _now;

    public ShiprocketApi(HttpClient http, string email, string password, Func<DateTime> utcNow = null)
    {
        _http = http;
        _email = (email ?? "").Trim();
        _password = password ?? "";
        _now = utcNow ?? (() => DateTime.UtcNow);
        if (_http.BaseAddress == null) _http.BaseAddress = new Uri(BaseUrl);
    }

    public static bool IsConfigured(string email, string password) => !string.IsNullOrWhiteSpace(email) && !string.IsNullOrWhiteSpace(password);

    public static void ClearTokenCache() => Tokens.Clear();

    public async Task<string> GetTokenAsync(bool forceNew = false)
    {
        if (!forceNew && Tokens.TryGetValue(_email, out var t) && t.ExpiresUtc > _now()) return t.Token;
        using var doc = await SendAsync(HttpMethod.Post, "auth/login", new { email = _email, password = _password }, auth: false);
        var token = Str(doc.RootElement, "token");
        if (string.IsNullOrEmpty(token)) throw new ShiprocketException("Shiprocket login did not return a token.");
        // Token is valid 10 days (240 h); refresh a day early.
        Tokens[_email] = (token, _now().AddDays(9));
        return token;
    }

    public async Task<CourierQuote> ServiceabilityAsync(string pickupPin, string deliveryPin, decimal weightKg, bool cod)
    {
        var w = Math.Max(0.1m, weightKg).ToString("0.###", CultureInfo.InvariantCulture);
        var path = $"courier/serviceability/?pickup_postcode={Pincode.Normalize(pickupPin)}&delivery_postcode={Pincode.Normalize(deliveryPin)}&weight={w}&cod={(cod ? 1 : 0)}";
        using var doc = await SendAsync(HttpMethod.Get, path, null);
        var root = doc.RootElement;
        var q = new CourierQuote();
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("available_courier_companies", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            return q;

        int recommended = data.TryGetProperty("recommended_courier_company_id", out var rc) && rc.ValueKind == JsonValueKind.Number ? rc.GetInt32() : 0;
        var options = list.EnumerateArray().Select(c => new
        {
            Id = Int(c, "courier_company_id"),
            Name = Str(c, "courier_name"),
            Rate = Dec(c, "rate"),
            Days = Int(c, "estimated_delivery_days"),
            Cod = Int(c, "cod") == 1,
            City = Str(c, "city"),
            State = Str(c, "state")
        }).ToList();
        var pick = options.FirstOrDefault(o => o.Id == recommended && recommended != 0) ?? options.OrderBy(o => o.Rate).First();
        q.Available = true;
        q.Rate = pick.Rate;
        q.Days = pick.Days > 0 ? pick.Days : options.Where(o => o.Days > 0).Select(o => o.Days).DefaultIfEmpty(5).Min();
        q.Cod = options.Any(o => o.Cod);
        q.Courier = pick.Name;
        q.City = options.Select(o => o.City).FirstOrDefault(x => !string.IsNullOrEmpty(x));
        q.State = options.Select(o => o.State).FirstOrDefault(x => !string.IsNullOrEmpty(x));
        return q;
    }

    public async Task<(long OrderId, long ShipmentId)> CreateOrderAsync(ShiprocketOrder o)
    {
        var body = new Dictionary<string, object>
        {
            ["order_id"] = o.OrderNumber,
            ["order_date"] = o.OrderDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ["pickup_location"] = o.PickupLocation,
            ["billing_customer_name"] = o.FirstName,
            ["billing_last_name"] = o.LastName ?? "",
            ["billing_address"] = o.Address1,
            ["billing_address_2"] = o.Address2 ?? "",
            ["billing_city"] = o.City,
            ["billing_pincode"] = Pincode.Normalize(o.Pincode),
            ["billing_state"] = o.State,
            ["billing_country"] = "India",
            ["billing_email"] = o.Email ?? "",
            ["billing_phone"] = Phone10(o.Phone),
            ["shipping_is_billing"] = true,
            ["order_items"] = o.Items.Select(i => new Dictionary<string, object>
            {
                ["name"] = i.Name, ["sku"] = string.IsNullOrEmpty(i.Sku) ? "item-" + i.Name.GetHashCode().ToString("x") : i.Sku,
                ["units"] = i.Units, ["selling_price"] = i.UnitPrice, ["hsn"] = i.Hsn ?? ""
            }).ToList(),
            ["payment_method"] = o.Cod ? "COD" : "Prepaid",
            ["sub_total"] = o.SubTotal,
            ["length"] = o.LengthCm, ["breadth"] = o.BreadthCm, ["height"] = o.HeightCm,
            ["weight"] = Math.Max(0.1m, o.WeightKg)
        };
        using var doc = await SendAsync(HttpMethod.Post, "orders/create/adhoc", body);
        var r = doc.RootElement;
        long oid = Lng(r, "order_id"), sid = Lng(r, "shipment_id");
        if (sid == 0) throw new ShiprocketException("Shiprocket did not create the shipment: " + Truncate(r.GetRawText(), 300));
        return (oid, sid);
    }

    public async Task<(string Awb, string Courier)> AssignAwbAsync(long shipmentId, int? courierId = null)
    {
        var body = new Dictionary<string, object> { ["shipment_id"] = shipmentId };
        if (courierId.HasValue) body["courier_id"] = courierId.Value;
        using var doc = await SendAsync(HttpMethod.Post, "courier/assign/awb", body);
        var r = doc.RootElement;
        if (r.TryGetProperty("response", out var resp) && resp.TryGetProperty("data", out var d))
        {
            var awb = Str(d, "awb_code");
            if (!string.IsNullOrEmpty(awb)) return (awb, Str(d, "courier_name"));
        }
        throw new ShiprocketException("No AWB assigned: " + Truncate(r.GetRawText(), 300));
    }

    public async Task<string> GeneratePickupAsync(long shipmentId)
    {
        using var doc = await SendAsync(HttpMethod.Post, "courier/generate/pickup", new { shipment_id = new[] { shipmentId } });
        var r = doc.RootElement;
        return r.TryGetProperty("response", out var resp) ? Str(resp, "pickup_scheduled_date") : null;
    }

    public async Task<string> GenerateLabelAsync(long shipmentId)
    {
        using var doc = await SendAsync(HttpMethod.Post, "courier/generate/label", new { shipment_id = new[] { shipmentId } });
        return Str(doc.RootElement, "label_url");
    }

    public async Task<ShiprocketTracking> TrackAsync(string awb)
    {
        using var doc = await SendAsync(HttpMethod.Get, "courier/track/awb/" + Uri.EscapeDataString(awb), null);
        var t = new ShiprocketTracking { Awb = awb };
        var root = doc.RootElement;
        // Response is either { tracking_data: {...} } or { "<awb>": { tracking_data: {...} } }
        JsonElement td;
        if (!root.TryGetProperty("tracking_data", out td))
        {
            foreach (var p in root.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("tracking_data", out td)) break;
        }
        if (td.ValueKind != JsonValueKind.Object) return t;
        t.TrackUrl = Str(td, "track_url");
        if (td.TryGetProperty("shipment_track", out var st) && st.ValueKind == JsonValueKind.Array && st.GetArrayLength() > 0)
        {
            var first = st[0];
            t.Status = Str(first, "current_status");
            t.DeliveredDate = Str(first, "delivered_date");
            t.Edd = Str(first, "edd");
        }
        t.Delivered = string.Equals(t.Status, "Delivered", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(t.DeliveredDate) && t.DeliveredDate != "0000-00-00 00:00:00");
        return t;
    }

    public static string TrackingUrl(string awb) => "https://shiprocket.co/tracking/" + Uri.EscapeDataString(awb ?? "");

    async Task<JsonDocument> SendAsync(HttpMethod method, string path, object body, bool auth = true, bool retried = false)
    {
        using var req = new HttpRequestMessage(method, path);
        if (auth) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync());
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        if ((int)res.StatusCode == 401 && auth && !retried)
        {
            Tokens.TryRemove(_email, out _);
            return await SendAsync(method, path, body, auth, true);
        }
        if (!res.IsSuccessStatusCode)
        {
            string msg = json;
            try { msg = Str(JsonDocument.Parse(json).RootElement, "message") ?? json; } catch { }
            throw new ShiprocketException($"Shiprocket {path.Split('?')[0]} failed ({(int)res.StatusCode}): {Truncate(msg, 300)}");
        }
        try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json); }
        catch (JsonException) { throw new ShiprocketException("Shiprocket returned an unreadable answer."); }
    }

    public static string Phone10(string phone)
    {
        var ph = new string((phone ?? "").Where(char.IsDigit).ToArray());
        return ph.Length > 10 ? ph.Substring(ph.Length - 10) : ph;
    }

    static string Truncate(string s, int n) => s == null ? null : (s.Length <= n ? s : s.Substring(0, n));

    static string Str(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null };
    }

    static int Int(JsonElement el, string name)
    {
        var s = Str(el, name);
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? (int)d : 0;
    }

    static long Lng(JsonElement el, string name)
    {
        var s = Str(el, name);
        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    static decimal Dec(JsonElement el, string name)
    {
        var s = Str(el, name);
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }
}

public class ShiprocketOrder
{
    public string OrderNumber { get; set; }
    public DateTime OrderDate { get; set; }
    public string PickupLocation { get; set; }
    public string FirstName { get; set; }
    public string LastName { get; set; }
    public string Address1 { get; set; }
    public string Address2 { get; set; }
    public string City { get; set; }
    public string Pincode { get; set; }
    public string State { get; set; }
    public string Email { get; set; }
    public string Phone { get; set; }
    public bool Cod { get; set; }
    public decimal SubTotal { get; set; }
    public decimal WeightKg { get; set; }
    public decimal LengthCm { get; set; } = 20;
    public decimal BreadthCm { get; set; } = 15;
    public decimal HeightCm { get; set; } = 10;
    public List<ShiprocketItem> Items { get; set; } = new();
}

public class ShiprocketItem
{
    public string Name { get; set; }
    public string Sku { get; set; }
    public int Units { get; set; }
    public decimal UnitPrice { get; set; }
    public string Hsn { get; set; }
}

public class ShiprocketTracking
{
    public string Awb { get; set; }
    public string Status { get; set; }
    public string DeliveredDate { get; set; }
    public string Edd { get; set; }
    public string TrackUrl { get; set; }
    public bool Delivered { get; set; }
}

public class ShiprocketException : Exception
{
    public ShiprocketException(string message) : base(message) { }
}
