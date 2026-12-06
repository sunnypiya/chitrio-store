using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Chitrio.Locale.Core;

/// <summary>One country pack (ARCHITECTURE 7.2). Pure data: no Smartstore types, so it is unit-tested on its own.</summary>
public sealed class CountryPack
{
    public string Key { get; set; }
    public string Country { get; set; }
    public int Version { get; set; }
    public string Name { get; set; }
    public PackLocale Locale { get; set; } = new();
    public PackTime Time { get; set; } = new();
    public PackCurrency Currency { get; set; } = new();
    public PackTax Tax { get; set; } = new();
    public PackAddress Address { get; set; } = new();
    public List<PackState> States { get; set; } = new();
    public PackPhone Phone { get; set; } = new();
    public PackPayments Payments { get; set; } = new();
    public PackShipping Shipping { get; set; } = new();
    public PackLegal Legal { get; set; } = new();
    public PackNotify Notify { get; set; } = new();
    public PackUnits Units { get; set; } = new();
    public Dictionary<string, bool> Features { get; set; } = new();

    /// <summary>The pack exactly as other modules read it (minified JSON, stored in ChitrioLocaleSettings.PackJson).</summary>
    [JsonIgnore] public string Json { get; set; }

    public bool Feature(string key, bool fallback = false) => Features != null && Features.TryGetValue(key, out var v) ? v : fallback;
    public bool HasField(string f) => Address?.Fields?.Contains(f) == true;
    public bool IsRequired(string f) => Address?.Required?.Contains(f) == true;
    public string Label(string f, string fallback) => Address?.Labels != null && Address.Labels.TryGetValue(f, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
}

public sealed class PackLocale { public string Default { get; set; } public List<string> Offered { get; set; } = new(); public bool Rtl { get; set; } }
public sealed class PackTime { public string DefaultTz { get; set; } public string WeekStart { get; set; } public string DateFormat { get; set; } }
public sealed class PackCurrency
{
    public string Primary { get; set; }
    public string Name { get; set; }
    public string DisplayLocale { get; set; }
    public string Format { get; set; }
    public bool PricesIncludeTax { get; set; }
}
public sealed class PackRate { public string State { get; set; } public decimal Rate { get; set; } }
public sealed class PackTax
{
    public string Engine { get; set; }
    public string IdLabel { get; set; }
    public bool IdRequired { get; set; }
    public string Category { get; set; }
    public string LabelIncl { get; set; }
    public string LabelExcl { get; set; }
    public bool ShippingTaxable { get; set; }
    public List<PackRate> Rates { get; set; } = new();
    public List<PackRate> DemoRates { get; set; } = new();
    public string OwnerNote { get; set; }
}
public sealed class PackPostal { public string Regex { get; set; } public string Lookup { get; set; } public string Keyboard { get; set; } public string Placeholder { get; set; } }
public sealed class PackAddress
{
    public List<string> Fields { get; set; } = new();
    public List<string> Required { get; set; } = new();
    public Dictionary<string, string> Labels { get; set; } = new();
    public PackPostal Postal { get; set; } = new();
    public string StateSource { get; set; }
}
public sealed class PackState { public string Code { get; set; } public string Name { get; set; } }
public sealed class PackPhone { public string Dial { get; set; } public string NationalRegex { get; set; } public bool Required { get; set; } public string Placeholder { get; set; } }
public sealed class PackCod { public bool Allowed { get; set; } }
public sealed class PackPayments { public List<string> Gateways { get; set; } = new(); public PackCod Cod { get; set; } = new(); public string InstantQr { get; set; } }
public sealed class PackShipping
{
    public List<string> Engines { get; set; } = new();
    public List<string> Couriers { get; set; } = new();
    public decimal StandardRate { get; set; }
    public decimal FreeAbove { get; set; }
    public string StandardName { get; set; }
    public string PickupName { get; set; }
}
public sealed class PackLegal { public List<string> Pages { get; set; } = new(); public string Templates { get; set; } public int ReturnDays { get; set; } }
public sealed class PackNotify { public List<string> Channels { get; set; } = new(); }
public sealed class PackUnits { public string Weight { get; set; } public string Length { get; set; } }

public static class PackParser
{
    public static readonly string[] TaxEngines = { "gst_in", "sales_tax_simple", "gst_hst_ca", "vat_inclusive", "none" };
    public static readonly string[] Gateways = { "stripe", "paypal", "razorpay" };
    public const decimal MaxRate = 30m;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>Parses and validates. Returns null and the list of problems when the pack is not usable.</summary>
    public static CountryPack Parse(string json, out List<string> errors)
    {
        errors = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) { errors.Add("empty pack"); return null; }
        CountryPack p;
        try
        {
            p = JsonSerializer.Deserialize<CountryPack>(json, Options);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            p.Json = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (Exception ex) { errors.Add("not valid JSON: " + ex.Message); return null; }
        if (p == null) { errors.Add("empty pack"); return null; }
        errors.AddRange(Validate(p));
        return errors.Count == 0 ? p : null;
    }

    public static List<string> Validate(CountryPack p)
    {
        var e = new List<string>();
        if (p.Country == null || !Regex.IsMatch(p.Country, "^[A-Z]{2}$")) e.Add("country must be two capital letters");
        if (p.Key == null || p.Country == null || p.Key != p.Country.ToLowerInvariant()) e.Add("key must be the country code in small letters");
        if (p.Version < 1) e.Add("version must be 1 or more");
        if (p.Currency?.Primary == null || !Regex.IsMatch(p.Currency.Primary, "^[A-Z]{3}$")) e.Add("currency.primary must be a three letter code");
        if (string.IsNullOrWhiteSpace(p.Currency?.Format) || !p.Currency.Format.Contains('0')) e.Add("currency.format is missing");
        if (string.IsNullOrWhiteSpace(p.Currency?.Name)) e.Add("currency.name is missing");
        if (!IsCulture(p.Currency?.DisplayLocale)) e.Add("currency.display_locale is not a culture");
        if (!IsCulture(p.Locale?.Default)) e.Add("locale.default is not a culture");
        if (p.Locale?.Offered == null || p.Locale.Offered.Count == 0 || !p.Locale.Offered.Contains(p.Locale.Default)) e.Add("locale.offered must contain locale.default");
        if (string.IsNullOrWhiteSpace(p.Time?.DefaultTz) || !p.Time.DefaultTz.Contains('/')) e.Add("time.default_tz must be an IANA time zone");
        if (p.Tax?.Engine == null || !TaxEngines.Contains(p.Tax.Engine)) e.Add("tax.engine is not known");
        else
        {
            if (p.Tax.Engine == "vat_inclusive" && !p.Currency.PricesIncludeTax) e.Add("vat_inclusive needs currency.prices_include_tax true");
            if ((p.Tax.Engine == "sales_tax_simple" || p.Tax.Engine == "gst_hst_ca") && p.Currency.PricesIncludeTax) e.Add(p.Tax.Engine + " needs currency.prices_include_tax false");
            if (p.Tax.Engine != "gst_in" && p.Tax.Engine != "none" && string.IsNullOrWhiteSpace(p.Tax.Category)) e.Add("tax.category is missing");
        }
        e.AddRange(ValidateRates(p.Tax?.Rates, "tax.rates"));
        e.AddRange(ValidateRates(p.Tax?.DemoRates, "tax.demo_rates"));
        foreach (var g in p.Payments?.Gateways ?? new()) if (!Gateways.Contains(g)) e.Add("payments.gateways: unknown gateway " + g);
        if (p.Units?.Weight is not ("kg" or "lb")) e.Add("units.weight must be kg or lb");
        if (p.Units?.Length is not ("cm" or "inch")) e.Add("units.length must be cm or inch");
        if (p.Phone?.Dial == null || !Regex.IsMatch(p.Phone.Dial, @"^\+\d{1,4}$")) e.Add("phone.dial must look like +1");
        if (!RegexOk(p.Phone?.NationalRegex)) e.Add("phone.national_regex does not compile");
        if (!RegexOk(p.Address?.Postal?.Regex)) e.Add("address.postal.regex does not compile");
        if (p.Address?.Fields == null || p.Address.Fields.Count == 0) e.Add("address.fields is missing");
        foreach (var r in p.Address?.Required ?? new()) if (p.Address.Fields?.Contains(r) != true) e.Add("address.required has a field that is not in address.fields: " + r);
        if (p.Address?.Fields?.Contains("postal") == true && p.Country != "IN" && string.IsNullOrEmpty(p.Address.Postal?.Regex)) e.Add("address.postal.regex is missing");
        var codes = new HashSet<string>();
        foreach (var s in p.States ?? new())
        {
            if (s.Code == null || !Regex.IsMatch(s.Code, "^[A-Z]{2,3}$") || string.IsNullOrWhiteSpace(s.Name)) e.Add("states: bad entry");
            else if (!codes.Add(s.Code)) e.Add("states: " + s.Code + " is listed twice");
        }
        if (p.Shipping != null && (p.Shipping.StandardRate < 0 || p.Shipping.FreeAbove < 0)) e.Add("shipping amounts can not be negative");
        return e;
    }

    private static IEnumerable<string> ValidateRates(List<PackRate> rates, string where)
    {
        var seen = new HashSet<string>();
        foreach (var r in rates ?? new())
        {
            if (r.State == null || !Regex.IsMatch(r.State, @"^(\*|[A-Z]{2,3})$")) yield return where + ": bad state code";
            else if (!seen.Add(r.State)) yield return where + ": " + r.State + " is listed twice";
            if (r.Rate < 0 || r.Rate > MaxRate) yield return where + ": rate must be between 0 and " + MaxRate.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static bool IsCulture(string s) => s != null && Regex.IsMatch(s, "^[a-z]{2}-[A-Z]{2}$");
    private static bool RegexOk(string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return true;
        try { _ = new Regex(pattern); return true; } catch { return false; }
    }
}

/// <summary>The packs shipped inside the module (Packs/*.json, embedded).</summary>
public static class PackCatalog
{
    public static readonly string[] Countries = { "IN", "US", "CA", "AE" };

    public static string ReadJson(string country)
    {
        if (country == null || !Regex.IsMatch(country, "^[A-Za-z]{2}$")) return null;
        using var s = typeof(PackCatalog).Assembly.GetManifestResourceStream("Chitrio.Locale.Packs." + country.ToLowerInvariant() + ".json");
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    public static CountryPack Load(string country, out List<string> errors)
    {
        var json = ReadJson(country);
        if (json == null) { errors = new List<string> { "no pack for " + country }; return null; }
        return PackParser.Parse(json, out errors);
    }
}
