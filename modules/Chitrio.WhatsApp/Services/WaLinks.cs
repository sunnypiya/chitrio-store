using System.Security.Cryptography;
using System.Text;

namespace Chitrio.WhatsApp.Services;

/// <summary>
/// Signed one-tap links. A link carries what it opens (o = owner order page, t = buyer tracking page, c = cart), the id,
/// an expiry and an HMAC with the store's own secret. Nothing else is trusted: the page re-reads the order from the database.
/// </summary>
public static class WaLinks
{
    public const string Owner = "o", Track = "t", Cart = "c";
    public static readonly TimeSpan OwnerTtl = TimeSpan.FromDays(30);
    public static readonly TimeSpan TrackTtl = TimeSpan.FromDays(60);
    public static readonly TimeSpan CartTtl = TimeSpan.FromDays(3);

    public static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string Sign(string secret, string kind, int id, long exp)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes("chitriowa|" + secret));
        var mac = h.ComputeHash(Encoding.UTF8.GetBytes($"{kind}|{id}|{exp}"));
        return Convert.ToBase64String(mac, 0, 18).Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The full https link: {base}/chitrio/wa/{kind}/{id}?e={exp}&amp;s={sig}[&amp;a=action].</summary>
    public static string Build(string baseUrl, string secret, string kind, int id, TimeSpan ttl, DateTime utcNow, string action = null)
    {
        long exp = new DateTimeOffset(utcNow.Add(ttl)).ToUnixTimeSeconds();
        var url = $"{baseUrl.TrimEnd('/')}/chitrio/wa/{kind}/{id}?e={exp}&s={Sign(secret, kind, id, exp)}";
        return action == null ? url : url + "&a=" + Uri.EscapeDataString(action);
    }

    public static bool Verify(string secret, string kind, int id, long exp, string sig, DateTime utcNow)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(sig) || id <= 0) return false;
        if (DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(exp, 0, 253402300799)).UtcDateTime < utcNow) return false;
        var want = Encoding.ASCII.GetBytes(Sign(secret, kind, id, exp));
        var got = Encoding.ASCII.GetBytes(sig);
        return want.Length == got.Length && CryptographicOperations.FixedTimeEquals(want, got);
    }
}
