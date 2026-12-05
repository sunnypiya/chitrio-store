using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Data;
using System.Threading;
using System.Net.Http;
using System.Text.Json;
using Chitrio.Login.Settings;

namespace Chitrio.Login.Services;

/// <summary>
/// Used assertion ids (single use), kept in the shop database so a restart cannot reopen a replay window. The unique
/// index makes the burn atomic: a second insert of the same jti fails = replay. Any database error also refuses (fail closed).
/// </summary>
public sealed class JtiStore
{
    static long _lastSweep;
    readonly SmartDbContext _db;

    public JtiStore(SmartDbContext db) { _db = db; }

    /// <summary>True the first time a jti is seen; false on a replay or when it cannot be recorded. Kept until exp + 5 minutes.</summary>
    public async Task<bool> BurnAsync(string jti, long exp)
    {
        if (string.IsNullOrEmpty(jti) || jti.Length > 100) return false;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), keep = Math.Max(exp, now) + 300;
        try
        {
            if (now - Interlocked.Read(ref _lastSweep) > 600)
            {
                Interlocked.Exchange(ref _lastSweep, now);
                await _db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ChitrioLoginJti WHERE ExpiresUnix < {now}");
            }
            return await _db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ChitrioLoginJti (Jti, ExpiresUnix) VALUES ({jti}, {keep})") == 1;
        }
        catch { return false; }
    }
}

/// <summary>
/// Which methods the broker has switched on (GET {BrokerUrl}/api/StoreAuth/status?shop=host). Cached 5 minutes per host;
/// unreachable or bad answer = both off (no dead buttons), retried after 1 minute.
/// </summary>
public sealed class BrokerStatus
{
    public const string HttpClientName = "ChitrioLoginBroker";
    readonly IHttpClientFactory _http;
    readonly ConcurrentDictionary<string, (bool Google, bool Otp, DateTime Until)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public BrokerStatus(IHttpClientFactory http) { _http = http; }

    public async Task<(bool Google, bool Otp)> GetAsync(ChitrioLoginSettings s, string host)
    {
        if (!s.CheckBrokerStatus) return (true, true);
        string key = s.BrokerUrl + "|" + host;
        if (_cache.TryGetValue(key, out var c) && c.Until > DateTime.UtcNow) return (c.Google, c.Otp);
        bool g = false, o = false; var ttl = TimeSpan.FromMinutes(1);
        try
        {
            using var res = await _http.CreateClient(HttpClientName).GetAsync(s.BrokerUrl.TrimEnd('/') + "/api/StoreAuth/status?shop=" + Uri.EscapeDataString(host));
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                g = doc.RootElement.TryGetProperty("google", out var gv) && gv.ValueKind == JsonValueKind.True;
                o = doc.RootElement.TryGetProperty("otp", out var ov) && ov.ValueKind == JsonValueKind.True;
                ttl = TimeSpan.FromMinutes(5);
            }
        }
        catch { /* broker unreachable: hide the buttons for a minute */ }
        _cache[key] = (g, o, DateTime.UtcNow + ttl);
        return (g, o);
    }
}
