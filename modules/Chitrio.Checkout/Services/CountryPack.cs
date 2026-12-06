using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chitrio.Checkout.Services;

/// <summary>
/// The shop's country pack as the checkout needs it (address form, phone, postal code, payment and feature switches).
/// Pure data + rules, no Smartstore types: read from <c>ChitrioLocaleSettings.CountryCode</c> and <c>ChitrioLocaleSettings.PackJson</c>.
/// India (or no pack) means "the checkout as it always was": <see cref="IsIndia"/> is true and nothing here is used.
/// </summary>
public sealed class CountryPack
{
    public const string CountryKey = "ChitrioLocaleSettings.CountryCode";
    public const string PackKey = "ChitrioLocaleSettings.PackJson";

    static readonly string[] DefaultFields = ["name", "email", "phone", "line1", "line2", "city", "state", "postal"];
    static readonly HashSet<string> KnownFields = new(DefaultFields, StringComparer.OrdinalIgnoreCase);

    public string Country { get; private set; } = "IN";
    public bool IsIndia { get; private set; } = true;
    public string Currency { get; private set; }
    public bool PricesIncludeTax { get; private set; } = true;
    public string TaxLabelIncl { get; private set; }

    public List<string> Fields { get; private set; } = [.. DefaultFields];
    public HashSet<string> Required { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Labels { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public string PostalRegex { get; private set; }
    public string PostalKeyboard { get; private set; } = "text";
    public string PostalPlaceholder { get; private set; }

    public string Dial { get; private set; } = "+91";
    public string NationalRegex { get; private set; }
    public bool PhoneRequired { get; private set; }
    public string PhonePlaceholder { get; private set; }

    public bool CodAllowed { get; private set; } = true;
    public List<string> Gateways { get; private set; } = [];
    readonly Dictionary<string, bool> _features = new(StringComparer.OrdinalIgnoreCase);

    public static CountryPack India { get; } = new();

    public bool Has(string field) => Fields.Contains(field, StringComparer.OrdinalIgnoreCase);
    public bool IsRequired(string field) => Has(field) && Required.Contains(field);
    public bool HasPostal => Has("postal");

    /// <summary>Feature switch from the pack. India (no pack) has every feature; abroad a missing key is off.</summary>
    public bool Feature(string key) => IsIndia || (_features.TryGetValue(key, out var on) && on);

    public string Label(string field) => Labels.TryGetValue(field, out var l) && !string.IsNullOrWhiteSpace(l) ? l : field switch
    {
        "name" => "Full name",
        "email" => "Email",
        "phone" => "Phone",
        "line1" => "Street address",
        "line2" => "Apt, suite (optional)",
        "city" => "City",
        "state" => "State",
        "postal" => "Postal code",
        _ => field
    };

    /// <summary>
    /// Resolves the pack. Country IN / empty, or no PackJson at all = India (unchanged checkout).
    /// A pack that lacks keys (or does not parse) is completed from the built-in schema of its country.
    /// </summary>
    public static CountryPack Resolve(string countryCode, string packJson)
    {
        var cc = (countryCode ?? "").Trim().ToUpperInvariant();
        if (cc.Length == 0 || cc == "IN" || string.IsNullOrWhiteSpace(packJson)) return India;

        JsonElement root = default;
        var parsed = false;
        try
        {
            using var doc = JsonDocument.Parse(packJson);
            root = doc.RootElement.Clone();
            parsed = root.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { }

        if (parsed && Str(root, "country") is { Length: 2 } pc)
        {
            // The applied pack wins over a stale country setting, except that India never gets a foreign form by accident.
            pc = pc.ToUpperInvariant();
            if (pc == "IN") return India;
            cc = pc;
        }

        var p = BuiltIn(cc);
        if (!parsed) return p;

        if (Obj(root, "currency") is { } cur)
        {
            p.Currency = Str(cur, "primary") ?? p.Currency;
            if (Bool(cur, "prices_include_tax") is { } incl) p.PricesIncludeTax = incl;
        }
        if (Obj(root, "tax") is { } tax) p.TaxLabelIncl = Str(tax, "label_incl") ?? p.TaxLabelIncl;

        if (Obj(root, "address") is { } addr)
        {
            var fields = StrList(addr, "fields")?.Where(KnownFields.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (fields is { Count: > 0 })
            {
                // Name, street and city are always asked: an order without them can not be delivered.
                foreach (var must in new[] { "name", "line1", "city" }) if (!fields.Contains(must, StringComparer.OrdinalIgnoreCase)) fields.Add(must);
                p.Fields = fields;
            }
            if (StrList(addr, "required") is { } req) p.Required = new(req.Where(KnownFields.Contains), StringComparer.OrdinalIgnoreCase);
            if (Obj(addr, "labels") is { } labels)
            {
                foreach (var l in labels.EnumerateObject())
                {
                    if (l.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(l.Value.GetString())) p.Labels[l.Name] = l.Value.GetString().Trim();
                }
            }
            if (Obj(addr, "postal") is { } postal)
            {
                if (postal.TryGetProperty("regex", out var rx) && rx.ValueKind == JsonValueKind.String) p.PostalRegex = SafeRegex(rx.GetString());
                p.PostalKeyboard = Str(postal, "keyboard") ?? p.PostalKeyboard;
                if (postal.TryGetProperty("placeholder", out var ph) && ph.ValueKind == JsonValueKind.String) p.PostalPlaceholder = ph.GetString();
            }
        }

        if (Obj(root, "phone") is { } phone)
        {
            if (Str(phone, "dial") is { } dial && Regex.IsMatch(dial.Trim(), @"^\+\d{1,4}$")) p.Dial = dial.Trim();
            if (phone.TryGetProperty("national_regex", out var nrx) && nrx.ValueKind == JsonValueKind.String) p.NationalRegex = SafeRegex(nrx.GetString());
            if (Bool(phone, "required") is { } pr) p.PhoneRequired = pr;
            p.PhonePlaceholder = Str(phone, "placeholder") ?? p.PhonePlaceholder;
        }

        if (Obj(root, "payments") is { } pay)
        {
            if (StrList(pay, "gateways") is { } gw) p.Gateways = gw;
            if (Obj(pay, "cod") is { } cod && Bool(cod, "allowed") is { } codOk) p.CodAllowed = codOk;
        }

        if (Obj(root, "features") is { } feats)
        {
            foreach (var f in feats.EnumerateObject())
            {
                if (f.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) p._features[f.Name] = f.Value.GetBoolean();
            }
        }

        p.Normalize();
        return p;
    }

    /// <summary>Built-in schema per country, used for every key the pack does not carry.</summary>
    public static CountryPack BuiltIn(string cc)
    {
        var p = new CountryPack { Country = cc, IsIndia = false, CodAllowed = false, PricesIncludeTax = false };
        p.Required = new(["name", "email", "line1", "city", "state", "postal"], StringComparer.OrdinalIgnoreCase);
        switch (cc)
        {
            case "US":
                p.Currency = "USD"; p.Dial = "+1"; p.NationalRegex = @"^[2-9]\d{9}$"; p.PhonePlaceholder = "(555) 123-4567";
                p.PostalRegex = @"^\d{5}(-\d{4})?$"; p.PostalKeyboard = "numeric"; p.PostalPlaceholder = "77001";
                p.Labels = L(("postal", "ZIP code"), ("state", "State"), ("line1", "Street address"), ("line2", "Apt, suite (optional)"), ("city", "City"));
                p.Gateways = ["stripe", "paypal"];
                break;
            case "CA":
                p.Currency = "CAD"; p.Dial = "+1"; p.NationalRegex = @"^[2-9]\d{9}$"; p.PhonePlaceholder = "(416) 555-0123";
                p.PostalRegex = @"^[ABCEGHJ-NPRSTVXY]\d[ABCEGHJ-NPRSTV-Z] ?\d[ABCEGHJ-NPRSTV-Z]\d$"; p.PostalKeyboard = "text"; p.PostalPlaceholder = "M5V 2T6";
                p.Labels = L(("postal", "Postal code"), ("state", "Province"), ("line1", "Street address"), ("line2", "Apt, suite (optional)"), ("city", "City"));
                p.Gateways = ["stripe", "paypal"];
                break;
            case "AE":
                p.Currency = "AED"; p.Dial = "+971"; p.NationalRegex = @"^0?5\d{8}$"; p.PhonePlaceholder = "50 123 4567"; p.PhoneRequired = true;
                p.PricesIncludeTax = true; p.TaxLabelIncl = "incl. VAT"; p.CodAllowed = true;
                p.Fields = ["name", "email", "phone", "line1", "line2", "city", "state"];
                p.Required = new(["name", "email", "phone", "line1", "city", "state"], StringComparer.OrdinalIgnoreCase);
                p.Labels = L(("state", "Emirate"), ("line1", "Building, street"), ("line2", "Area, landmark (optional)"), ("city", "City or area"));
                p.Gateways = ["stripe"];
                p._features["whatsapp_order"] = true; p._features["whatsapp_optin"] = true;
                break;
            default:
                p.Dial = ""; p.PostalKeyboard = "text";
                p.Required = new(["name", "email", "line1", "city"], StringComparer.OrdinalIgnoreCase);
                break;
        }
        p.Normalize();
        return p;
    }

    void Normalize()
    {
        // Abroad the order mails go to the buyer, so the email is always asked and always required.
        if (!Has("email")) Fields.Insert(Math.Min(1, Fields.Count), "email");
        Required.Add("email");
        Required.Add("name"); Required.Add("line1"); Required.Add("city");
        if (PhoneRequired) { if (!Has("phone")) Fields.Add("phone"); Required.Add("phone"); } else Required.Remove("phone");
        Required.RemoveWhere(x => !Has(x));
        if (!HasPostal) { PostalRegex = null; }
    }

    // ---- phone ---------------------------------------------------------------------------------

    string DialDigits => new((Dial ?? "").Where(char.IsDigit).ToArray());

    /// <summary>National number as digits: no dial code, no trunk zero, no punctuation. Null when nothing was typed.</summary>
    public string NationalPhone(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var t = raw.Trim();
        var d = new string(t.Where(char.IsDigit).ToArray());
        if (d.Length == 0) return null;
        var dial = DialDigits;
        if (dial.Length > 0)
        {
            if (t.StartsWith('+') || t.StartsWith("00"))
            {
                if (t.StartsWith("00")) d = d[2..];
                if (d.StartsWith(dial)) d = d[dial.Length..];
                else return null; // another country's number: not valid for this shop's form
            }
            else if (d.StartsWith(dial) && d.Length > dial.Length && !NationalOk(d) && NationalOk(d[dial.Length..]))
            {
                d = d[dial.Length..];
            }
        }
        return d;
    }

    bool NationalOk(string digits)
        => digits is { Length: >= 4 and <= 14 } && (string.IsNullOrEmpty(NationalRegex) || Regex.IsMatch(digits, NationalRegex, RegexOptions.None, TimeSpan.FromMilliseconds(200)));

    public bool PhoneValid(string raw) => NationalPhone(raw) is { } n && NationalOk(n);

    /// <summary>E.164 form (+ dial code + national number without trunk zero). Null when empty or not valid.</summary>
    public string ToE164(string raw)
    {
        if (!PhoneValid(raw)) return null;
        var n = NationalPhone(raw).TrimStart('0');
        if (DialDigits.Length == 0) return raw.Trim().StartsWith('+') && n.Length is >= 7 and <= 15 ? "+" + n : null;
        var e = "+" + DialDigits + n;
        return e.Length is >= 8 and <= 16 ? e : null;
    }

    /// <summary>Back from a stored E.164 number to what the buyer types in the box.</summary>
    public string FromStored(string stored) => NationalPhone(stored) ?? (string.IsNullOrWhiteSpace(stored) ? null : new string(stored.Where(char.IsDigit).ToArray()));

    // ---- postal --------------------------------------------------------------------------------

    public string NormalizePostal(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var v = Regex.Replace(raw.Trim(), @"\s+", " ").ToUpperInvariant();
        if (Country == "CA" && Regex.IsMatch(v, @"^[A-Z]\d[A-Z]\d[A-Z]\d$")) v = v[..3] + " " + v[3..];
        return v;
    }

    public bool PostalValid(string raw)
    {
        var v = NormalizePostal(raw);
        if (v == null) return false;
        if (v.Length > 12) return false;
        return string.IsNullOrEmpty(PostalRegex) || Regex.IsMatch(v, PostalRegex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
    }

    // ---- validation ----------------------------------------------------------------------------

    /// <summary>Field errors (English) for a posted form. Keys are the posted field names.</summary>
    public Dictionary<string, string> Validate(string fullName, string email, string phone, string line1, string city, int? stateId, string postal, bool statesOffered)
    {
        var e = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(fullName) || fullName.Trim().Length < 2) e["FullName"] = "Enter your name.";
        if (string.IsNullOrWhiteSpace(email) || !LooksLikeEmail(email)) e["Email"] = "Enter a valid email address. We send your order confirmation there.";
        if (Has("phone"))
        {
            if (string.IsNullOrWhiteSpace(phone)) { if (PhoneRequired) e["Phone"] = "Enter your phone number."; }
            else if (!PhoneValid(phone)) e["Phone"] = PhoneRequired ? "Enter a valid phone number." : "This phone number does not look right. You can leave it empty.";
        }
        if (string.IsNullOrWhiteSpace(line1) || line1.Trim().Length < 3) e["Address1"] = "Enter your " + Lower(Label("line1")) + ".";
        if (string.IsNullOrWhiteSpace(city)) e["City"] = "Enter your " + Lower(Label("city")) + ".";
        if (IsRequired("state") && statesOffered && stateId.GetValueOrDefault() == 0) e["StateProvinceId"] = "Choose your " + Lower(Label("state")) + ".";
        if (HasPostal)
        {
            if (string.IsNullOrWhiteSpace(postal)) { if (IsRequired("postal")) e["Pincode"] = "Enter your " + PostalWord() + "."; }
            else if (!PostalValid(postal)) e["Pincode"] = "Enter a valid " + PostalWord() + ".";
        }
        return e;
    }

    string PostalWord() { var l = Label("postal"); return l.StartsWith("ZIP", StringComparison.Ordinal) ? l : Lower(l); }
    static string Lower(string s) => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];

    public static bool LooksLikeEmail(string s)
        => s != null && s.Trim().Length <= 200 && Regex.IsMatch(s.Trim(), @"^[^@\s]+@[^@\s]+\.[^@\s.]{2,}$");

    // ---- json helpers --------------------------------------------------------------------------

    static Dictionary<string, string> L(params (string k, string v)[] items)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in items) d[k] = v;
        return d;
    }

    static JsonElement? Obj(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString().Trim() : null;

    static bool? Bool(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    static List<string> StrList(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return null;
        return v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString().Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToList();
    }

    /// <summary>A pattern from data must compile; a broken one means "no pattern" instead of a broken checkout.</summary>
    static string SafeRegex(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 200) return null;
        try { _ = new Regex(pattern); return pattern; } catch (ArgumentException) { return null; }
    }
}
