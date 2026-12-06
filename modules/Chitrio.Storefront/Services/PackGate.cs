using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Chitrio.Storefront.Services;

/// <summary>
/// Country gate (international build, 6 Dec 2026). The shop's country is the setting ChitrioLocaleSettings.CountryCode
/// (missing or empty = IN) and the resolved country pack is ChitrioLocaleSettings.PackJson, both written by Chitrio.Locale.
/// This module only READS them (no project reference). India-only features are OFF outside India unless the pack says otherwise.
/// Pure code: no Smartstore types, so it is unit tested as is. One copy per module, same logic.
/// </summary>
public sealed class PackGate
{
    public const string CountryKey = "ChitrioLocaleSettings.CountryCode";
    public const string PackKey = "ChitrioLocaleSettings.PackJson";

    public const string FCodShield = "cod_shield", FUpi = "upi", FGst = "gst", FPincode = "pincode", FShiprocket = "shiprocket",
        FRazorpay = "razorpay", FWhatsAppOrder = "whatsapp_order", FWhatsAppOptIn = "whatsapp_optin", FHindi = "hindi";

    /// <summary>India, no pack: everything on. This is today's behaviour.</summary>
    public static readonly PackGate India = new();

    readonly Dictionary<string, bool> _features = new(StringComparer.OrdinalIgnoreCase);

    public string Country { get; private set; } = "IN";
    public bool IsIndia => Country == "IN";
    /// <summary>ISO currency of the shop (pack currency.primary, else by country, else null = ask Smartstore).</summary>
    public string Currency { get; private set; } = "INR";
    public string Dial { get; private set; } = "+91";
    public bool CodAllowed { get; private set; } = true;
    public bool PricesIncludeTax { get; private set; } = true;
    /// <summary>Label of the shop's tax number ("GSTIN" in India, "TRN" in UAE, empty when none).</summary>
    public string TaxIdLabel { get; private set; } = "GSTIN";
    public string StateLabel { get; private set; } = "State";
    public string PostalLabel { get; private set; } = "Pincode";
    public bool HasPostal { get; private set; } = true;
    /// <summary>IANA time zone of the shop for "today" and daily summaries (pack time.default_tz).</summary>
    public string TimeZoneId { get; private set; } = "Asia/Kolkata";

    public bool CodShield => Has(FCodShield);
    public bool Upi => Has(FUpi);
    public bool Gst => Has(FGst);
    public bool Pincode => Has(FPincode);
    public bool Shiprocket => Has(FShiprocket);
    public bool Razorpay => Has(FRazorpay);
    public bool WhatsAppOrder => Has(FWhatsAppOrder);
    public bool WhatsAppOptIn => Has(FWhatsAppOptIn);
    public bool Hindi => Has(FHindi);
    /// <summary>True when any India money/delivery block (UPI, COD shield, GST, pincode, Shiprocket) is on.</summary>
    public bool AnyIndiaCommerce => CodShield || Upi || Gst || Pincode || Shiprocket;

    /// <summary>features.&lt;key&gt; from the pack. No pack: India = on; UAE keeps WhatsApp; everything else off.</summary>
    public bool Has(string feature)
    {
        if (string.IsNullOrEmpty(feature)) return IsIndia;
        if (_features.TryGetValue(feature, out var on)) return on;
        if (IsIndia) return true;
        return Country == "AE" && (feature == FWhatsAppOrder || feature == FWhatsAppOptIn);
    }

    public static PackGate Parse(string countryCode, string packJson)
    {
        var g = new PackGate();
        var cc = (countryCode ?? "").Trim().ToUpperInvariant();
        if (cc.Length == 2) g.Country = cc;
        if (!g.IsIndia)
        {
            // Safe fallbacks when the pack is missing or broken: nothing India-only may leak abroad.
            g.Currency = cc switch { "US" => "USD", "CA" => "CAD", "AE" => "AED", "GB" => "GBP", _ => null };
            g.Dial = cc switch { "US" or "CA" => "+1", "AE" => "+971", "GB" => "+44", _ => "" };
            g.CodAllowed = cc == "AE";
            g.PricesIncludeTax = cc == "AE";
            g.TaxIdLabel = cc == "AE" ? "TRN" : "";
            g.StateLabel = cc switch { "CA" => "Province", "AE" => "Emirate", _ => "State" };
            g.PostalLabel = cc switch { "US" => "ZIP code", _ => "Postal code" };
            g.HasPostal = cc != "AE";
            g.TimeZoneId = cc switch { "US" => "America/Chicago", "CA" => "America/Toronto", "AE" => "Asia/Dubai", "GB" => "Europe/London", _ => "UTC" };
        }
        if (string.IsNullOrWhiteSpace(packJson)) return g;
        try
        {
            using var doc = JsonDocument.Parse(packJson);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return g;
            if (Obj(r, "features", out var f))
            {
                foreach (var p in f.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.True) g._features[p.Name] = true;
                    else if (p.Value.ValueKind == JsonValueKind.False) g._features[p.Name] = false;
                }
            }
            if (Obj(r, "currency", out var cur))
            {
                var c = Str(cur, "primary");
                if (c != null && c.Length == 3) g.Currency = c.ToUpperInvariant();
                if (cur.TryGetProperty("prices_include_tax", out var pit) && pit.ValueKind is JsonValueKind.True or JsonValueKind.False) g.PricesIncludeTax = pit.GetBoolean();
            }
            if (Obj(r, "phone", out var ph) && Str(ph, "dial") is string dial) g.Dial = dial;
            if (Obj(r, "payments", out var pay) && Obj(pay, "cod", out var cod) && cod.TryGetProperty("allowed", out var al)
                && al.ValueKind is JsonValueKind.True or JsonValueKind.False) g.CodAllowed = al.GetBoolean();
            if (Obj(r, "tax", out var tax) && tax.TryGetProperty("id_label", out var il) && il.ValueKind == JsonValueKind.String) g.TaxIdLabel = il.GetString() ?? "";
            if (Obj(r, "time", out var tm) && Str(tm, "default_tz") is string tz) g.TimeZoneId = tz;
            if (Obj(r, "address", out var ad))
            {
                if (Obj(ad, "labels", out var lb))
                {
                    if (Str(lb, "state") is string sl) g.StateLabel = sl;
                    if (Str(lb, "postal") is string pl) g.PostalLabel = pl;
                }
                if (ad.TryGetProperty("fields", out var fl) && fl.ValueKind == JsonValueKind.Array)
                {
                    var has = false;
                    foreach (var x in fl.EnumerateArray()) if (x.ValueKind == JsonValueKind.String && x.GetString() == "postal") has = true;
                    g.HasPostal = has;
                }
            }
        }
        catch (JsonException) { /* broken pack: keep the safe fallbacks above */ }
        return g;
    }

    /// <summary>Minutes to add to UTC for the shop's local time right now (India: 330). Unknown zone: 0.</summary>
    public int UtcOffsetMinutes(DateTime utcNow)
    {
        if (IsIndia && TimeZoneId == "Asia/Kolkata") return 330;
        try { return (int)TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId).GetUtcOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).TotalMinutes; }
        catch (Exception) { return 0; }
    }

    static bool Obj(JsonElement parent, string name, out JsonElement value)
        => parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object;

    static string Str(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
}
