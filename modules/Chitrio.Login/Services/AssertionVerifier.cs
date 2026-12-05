using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chitrio.Login.Services;

/// <summary>What the broker proved about the shopper. Only these fields are used.</summary>
public sealed record LoginIdentity(string Method, string Subject, string Email, bool EmailVerified, string Phone, string Name);

/// <summary>
/// Checks the broker's assertion (compact JWS, ES256). Pure: no Smartstore types, so it is unit tested on its own.
/// Rules: alg must be ES256 (never "none"/HS*), kid must be one of the configured public keys, signature, iss, aud = this
/// shop's host, exp (30 s clock skew) and a lifetime of at most 120 s, nonce = the one in this browser's cookie, and the
/// jti is burned (a second use is a replay).
/// </summary>
public static class AssertionVerifier
{
    public const int MaxLifetimeSeconds = 120;
    public const int SkewSeconds = 30;
    static readonly Regex Phone = new(@"^\+[1-9]\d{7,14}$", RegexOptions.Compiled);

    public static string B64U(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromB64U(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 16384) return null;
        foreach (char c in s) if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')) return null;
        string t = s.Replace('-', '+').Replace('_', '/');
        switch (t.Length % 4) { case 2: t += "=="; break; case 3: t += "="; break; case 1: return null; }
        try { return Convert.FromBase64String(t); } catch { return null; }
    }

    /// <summary>Key id as the broker computes it: first 16 chars of base64url(SHA-256(SPKI)).</summary>
    public static string KeyId(byte[] spki) => B64U(SHA256.HashData(spki))[..16];

    /// <summary>Parses the settings value (base64 SPKI, PEM allowed; comma/new-line separated) into kid -> key. Bad entries are skipped.</summary>
    public static Dictionary<string, ECDsa> LoadKeys(string configured)
    {
        var keys = new Dictionary<string, ECDsa>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(configured)) return keys;
        string text = Regex.Replace(configured, "-----(BEGIN|END) PUBLIC KEY-----", m => m.Groups[1].Value == "BEGIN" ? "\n" : "\n");
        foreach (var raw in text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string b64 = Regex.Replace(raw, @"\s+", "");
            if (b64.Length < 40) continue;
            try
            {
                byte[] spki = Convert.FromBase64String(b64);
                var k = ECDsa.Create();
                k.ImportSubjectPublicKeyInfo(spki, out _);
                if (k.KeySize != 256) { k.Dispose(); continue; }
                keys[KeyId(spki)] = k;
            }
            catch { /* skip a broken entry */ }
        }
        return keys;
    }

    /// <summary>
    /// Verifies and returns the identity, or null with the reason: format | alg | kid | sig | iss | aud | exp | life |
    /// nonce | replay | identity.
    /// </summary>
    public static (LoginIdentity Identity, string Error) Verify(string jws, IReadOnlyDictionary<string, ECDsa> keys, string issuer, string audience,
        string expectedNonce, DateTimeOffset now, Func<string, long, bool> burnJti)
    {
        var parts = (jws ?? "").Split('.');
        if (parts.Length != 3) return (null, "format");
        byte[] hb = FromB64U(parts[0]), pb = FromB64U(parts[1]), sb = FromB64U(parts[2]);
        if (hb == null || pb == null || sb == null) return (null, "format");
        try
        {
            using var hd = JsonDocument.Parse(hb);
            if (!hd.RootElement.TryGetProperty("alg", out var alg) || alg.ValueKind != JsonValueKind.String || alg.GetString() != "ES256") return (null, "alg");
            string kid = hd.RootElement.TryGetProperty("kid", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            if (kid == null || keys == null || !keys.TryGetValue(kid, out var key)) return (null, "kid");
            if (sb.Length != 64 || !key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), sb, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return (null, "sig");

            using var pd = JsonDocument.Parse(pb);
            var p = pd.RootElement;
            string S(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            long L(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x) ? x : 0;
            bool B(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;

            if (string.IsNullOrEmpty(issuer) || S("iss") != issuer) return (null, "iss");
            if (string.IsNullOrEmpty(audience) || !string.Equals(S("aud"), audience, StringComparison.OrdinalIgnoreCase)) return (null, "aud");
            long t = now.ToUnixTimeSeconds(), exp = L("exp"), iat = L("iat");
            if (exp == 0 || iat == 0 || t > exp + SkewSeconds || iat > t + SkewSeconds) return (null, "exp");
            if (exp - iat > MaxLifetimeSeconds) return (null, "life");
            string nonce = S("nonce");
            if (string.IsNullOrEmpty(expectedNonce) || nonce == null
                || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(nonce), Encoding.UTF8.GetBytes(expectedNonce)))
                return (null, "nonce");
            string jti = S("jti");
            if (string.IsNullOrEmpty(jti) || jti.Length > 100 || !burnJti(jti, exp)) return (null, "replay");

            string amr = S("amr"), sub = S("sub");
            if (string.IsNullOrEmpty(sub) || sub.Length > 300) return (null, "identity");
            if (amr == "google")
            {
                string email = S("email")?.Trim().ToLowerInvariant();
                if (!sub.StartsWith("google:") || string.IsNullOrEmpty(email) || email.Length > 254 || !email.Contains('@') || !B("email_verified")) return (null, "identity");
                return (new LoginIdentity("google", sub, email, true, null, Clean(S("name"))), null);
            }
            if (amr == "otp")
            {
                string phone = S("phone_number");
                if (phone == null || !Phone.IsMatch(phone) || sub != "phone:" + phone || !B("phone_number_verified")) return (null, "identity");
                return (new LoginIdentity("otp", sub, null, false, phone, null), null);
            }
            return (null, "identity");
        }
        catch (JsonException) { return (null, "format"); }
    }

    static string Clean(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var s = new string(name.Where(c => !char.IsControl(c) && c != '<' && c != '>').ToArray()).Trim();
        return s.Length == 0 ? null : (s.Length > 100 ? s[..100] : s);
    }

    /// <summary>A same-site path to go back to, or "/". Refuses absolute URLs, "//host", "/\host", control characters and our own login paths.</summary>
    public static string SafeReturnPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 1000) return "/";
        string r = raw.Trim();
        if (r[0] != '/' || r.StartsWith("//") || r.StartsWith("/\\") || r.Any(c => char.IsControl(c) || c == '\\')) return "/";
        if (r.StartsWith("/chitrio/login", StringComparison.OrdinalIgnoreCase)) return "/";
        return r;
    }

    /// <summary>"Ravi Kumar Sharma" -> ("Ravi", "Kumar Sharma").</summary>
    public static (string First, string Last) SplitName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return (null, null);
        var p = name.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (p[0].Length > 100 ? p[0][..100] : p[0], p.Length > 1 ? (p[1].Length > 100 ? p[1][..100] : p[1]) : null);
    }

    /// <summary>The never-deliverable, unique email a phone-only customer gets (RFC 2606 ".invalid"; the shop requires an email).</summary>
    public static string PlaceholderEmail(string e164) =>
        $"m{e164.TrimStart('+')}.{Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant()}@phone.chitrio.invalid";

    public static bool IsPlaceholderEmail(string email) =>
        email != null && email.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);
}
