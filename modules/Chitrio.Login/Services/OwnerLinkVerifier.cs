using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chitrio.Login.Services;

/// <summary>What an owner sign-in link proved. Role: owner | manager | support. Target: admin | easy.</summary>
public sealed record OwnerLink(string Subject, string Role, string Target, string Name, string Jti, long Exp);

/// <summary>
/// Checks an owner sign-in link ("Open admin" in the Chitrio app). Same wire format and keys as the shopper assertion
/// (compact JWS, ES256, the PUBLIC keys in ChitrioLoginSettings.PublicKeys) but a different kind of token, and each
/// verifier refuses the other kind: an owner link must carry use = "shop-admin" and amr = "owner"; it has no browser
/// nonce and lives at most 10 minutes. Pure: no Smartstore types, so it is unit tested on its own.
/// Rules: alg ES256 only, kid = a configured key, signature, iss, aud = THIS shop's host, use, exp (30 s skew) and a
/// lifetime of at most 600 s, a known role and target, and the jti is burned (a second use is a replay).
/// </summary>
public static class OwnerLinkVerifier
{
    public const int MaxLifetimeSeconds = 600;
    public const string Use = "shop-admin";
    public const string Amr = "owner";

    /// <summary>Returns the link, or null with the reason: format | alg | kid | sig | iss | aud | use | exp | life | identity | replay.</summary>
    public static (OwnerLink Link, string Error) Verify(string jws, IReadOnlyDictionary<string, ECDsa> keys, string issuer, string audience,
        DateTimeOffset now, Func<string, long, bool> burnJti)
    {
        var parts = (jws ?? "").Split('.');
        if (parts.Length != 3) return (null, "format");
        byte[] hb = AssertionVerifier.FromB64U(parts[0]), pb = AssertionVerifier.FromB64U(parts[1]), sb = AssertionVerifier.FromB64U(parts[2]);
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

            if (string.IsNullOrEmpty(issuer) || S("iss") != issuer) return (null, "iss");
            if (string.IsNullOrEmpty(audience) || !string.Equals(S("aud"), audience, StringComparison.OrdinalIgnoreCase)) return (null, "aud");
            if (S("use") != Use || S("amr") != Amr) return (null, "use");
            long t = now.ToUnixTimeSeconds(), exp = L("exp"), iat = L("iat");
            if (exp == 0 || iat == 0 || t > exp + AssertionVerifier.SkewSeconds || iat > t + AssertionVerifier.SkewSeconds) return (null, "exp");
            if (exp - iat > MaxLifetimeSeconds) return (null, "life");
            string sub = S("sub"), role = S("role"), to = S("to");
            if (string.IsNullOrEmpty(sub) || sub.Length > 200 || !sub.StartsWith("chitrio:", StringComparison.Ordinal)
                || role is not ("owner" or "manager" or "support") || to is not ("admin" or "easy"))
                return (null, "identity");
            string jti = S("jti");
            if (string.IsNullOrEmpty(jti) || jti.Length > 100 || !burnJti(jti, exp)) return (null, "replay");
            string name = S("name");
            if (name != null) name = new string(name.Where(c => !char.IsControl(c) && c != '<' && c != '>').ToArray()).Trim();
            return (new OwnerLink(sub, role, to, string.IsNullOrEmpty(name) ? null : (name.Length > 100 ? name[..100] : name), jti, exp), null);
        }
        catch (JsonException) { return (null, "format"); }
    }
}
