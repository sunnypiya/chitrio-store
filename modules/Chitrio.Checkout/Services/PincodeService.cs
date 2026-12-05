using System.Net.Http;
using System.Text.Json;
using Smartstore.Caching;

namespace Chitrio.Checkout.Services;

public class PincodeInfo
{
    public string Pincode { get; set; }
    public string City { get; set; }
    public string State { get; set; }
    public string StateCode { get; set; }
    public List<string> Areas { get; set; } = [];
    public bool Found { get; set; }
}

/// <summary>
/// Pincode -> city/state. Uses the public India Post lookup (cached 30 days) and falls back to the
/// pincode-prefix table below, which always gives the state even when the lookup is down.
/// </summary>
public class PincodeService
{
    public const string HttpClientName = "ChitrioPincode";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ICacheManager _cache;
    private readonly ILogger _logger;

    public PincodeService(IHttpClientFactory httpClientFactory, ICacheManager cache, ILogger<PincodeService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
    }

    public static bool IsValid(string pin) => pin != null && pin.Length == 6 && pin.All(char.IsDigit) && pin[0] != '0';

    public async Task<PincodeInfo> LookupAsync(string pin, bool online)
    {
        if (!IsValid(pin)) return new PincodeInfo { Pincode = pin };

        var fallback = new PincodeInfo { Pincode = pin, StateCode = StateFromPrefix(pin) };
        fallback.Found = fallback.StateCode != null;
        if (!online) return fallback;

        var hit = await _cache.GetAsync("chitrio:pincode:" + pin, async ctx =>
        {
            try
            {
                var c = _httpClientFactory.CreateClient(HttpClientName);
                using var res = await c.GetAsync("https://api.postalpincode.in/pincode/" + pin);
                if (!res.IsSuccessStatusCode) { ctx.ExpiresIn(TimeSpan.FromMinutes(10)); return (PincodeInfo)null; }
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                var first = doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0 ? doc.RootElement[0] : default;
                if (first.ValueKind != JsonValueKind.Object
                    || !first.TryGetProperty("PostOffice", out var pos) || pos.ValueKind != JsonValueKind.Array || pos.GetArrayLength() == 0)
                {
                    ctx.ExpiresIn(TimeSpan.FromDays(1));
                    return new PincodeInfo { Pincode = pin, Found = false };
                }

                string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
                var po = pos[0];
                var info = new PincodeInfo
                {
                    Pincode = pin,
                    City = S(po, "District") ?? S(po, "Block"),
                    State = S(po, "State"),
                    Found = true,
                    Areas = pos.EnumerateArray().Select(x => S(x, "Name")).Where(x => x.HasValue()).Distinct().Take(12).ToList()
                };
                ctx.ExpiresIn(TimeSpan.FromDays(30));
                return info;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Pincode lookup failed for {Pin}: {Msg}", pin, ex.Message);
                ctx.ExpiresIn(TimeSpan.FromMinutes(10));
                return (PincodeInfo)null;
            }
        });

        if (hit == null || !hit.Found) return fallback;
        hit.StateCode ??= StateCodeFromName(hit.State) ?? fallback.StateCode;
        return hit;
    }

    /// <summary>Two-letter state code (as in our StateProvince table) from the first 2-3 pincode digits.</summary>
    public static string StateFromPrefix(string pin)
    {
        if (!IsValid(pin)) return null;
        var p3 = int.Parse(pin[..3]);
        var p2 = p3 / 10;

        switch (p3)
        {
            case 160: return "CH";
            case 194: return "LA";
            case 246 or 248 or 249 or 262 or 263: return "UT";
            case 403: return "GA";
            case 605: return "PY";
            case 682 when pin.StartsWith("6825"): return "LD";
            case 737: return "SK";
            case 744: return "AN";
            case 790 or 791 or 792: return "AR";
            case 793 or 794: return "ML";
            case 795: return "MN";
            case 796: return "MZ";
            case 797 or 798: return "NL";
            case 799: return "TR";
            case 396 when pin.StartsWith("3962"): return "DH";
            case >= 813 and <= 816: return "JH";
            case >= 825 and <= 835: return "JH";
        }

        return p2 switch
        {
            11 => "DL",
            12 or 13 => "HR",
            14 or 15 or 16 => "PB",
            17 => "HP",
            18 or 19 => "JK",
            >= 20 and <= 28 => "UP",
            >= 30 and <= 34 => "RJ",
            >= 36 and <= 39 => "GJ",
            >= 40 and <= 44 => "MH",
            >= 45 and <= 48 => "MP",
            49 => "CT",
            50 => "TG",
            >= 51 and <= 53 => "AP",
            >= 56 and <= 59 => "KA",
            >= 60 and <= 66 => "TN",
            >= 67 and <= 69 => "KL",
            >= 70 and <= 74 => "WB",
            >= 75 and <= 77 => "OR",
            78 => "AS",
            >= 80 and <= 85 => "BR",
            _ => null
        };
    }

    static readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Andaman and Nicobar Islands"] = "AN", ["Andaman & Nicobar Islands"] = "AN", ["Andhra Pradesh"] = "AP", ["Arunachal Pradesh"] = "AR",
        ["Assam"] = "AS", ["Bihar"] = "BR", ["Chandigarh"] = "CH", ["Chhattisgarh"] = "CT", ["Chattisgarh"] = "CT",
        ["Dadra and Nagar Haveli and Daman and Diu"] = "DH", ["Dadra & Nagar Haveli"] = "DH", ["Daman & Diu"] = "DH", ["Dadra and Nagar Haveli"] = "DH", ["Daman and Diu"] = "DH",
        ["Delhi"] = "DL", ["New Delhi"] = "DL", ["Goa"] = "GA", ["Gujarat"] = "GJ", ["Haryana"] = "HR", ["Himachal Pradesh"] = "HP",
        ["Jammu and Kashmir"] = "JK", ["Jammu & Kashmir"] = "JK", ["Jharkhand"] = "JH", ["Karnataka"] = "KA", ["Kerala"] = "KL",
        ["Ladakh"] = "LA", ["Lakshadweep"] = "LD", ["Madhya Pradesh"] = "MP", ["Maharashtra"] = "MH", ["Manipur"] = "MN",
        ["Meghalaya"] = "ML", ["Mizoram"] = "MZ", ["Nagaland"] = "NL", ["Odisha"] = "OR", ["Orissa"] = "OR", ["Puducherry"] = "PY",
        ["Pondicherry"] = "PY", ["Punjab"] = "PB", ["Rajasthan"] = "RJ", ["Sikkim"] = "SK", ["Tamil Nadu"] = "TN", ["Telangana"] = "TG",
        ["Tripura"] = "TR", ["Uttar Pradesh"] = "UP", ["Uttarakhand"] = "UT", ["Uttaranchal"] = "UT", ["West Bengal"] = "WB"
    };

    public static string StateCodeFromName(string name) => name.HasValue() && _names.TryGetValue(name.Trim(), out var c) ? c : null;
}
