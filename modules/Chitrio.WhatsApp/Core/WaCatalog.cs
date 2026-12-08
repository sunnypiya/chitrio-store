using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chitrio.WhatsApp.Core;

/// <summary>One product line of the catalogue Chitrio answers WhatsApp questions from. Null = not sent.</summary>
public sealed class WaCatalogProduct
{
    public int Id { get; set; }
    public string Name { get; set; }
    public string NameHi { get; set; }
    public string Price { get; set; }
    public string OldPrice { get; set; }
    public bool InStock { get; set; }
    /// <summary>Counted pieces. Null when the shop does not count stock for this product.</summary>
    public int? Stock { get; set; }
    public string Category { get; set; }
    public string Unit { get; set; }
    public string Url { get; set; }
    public string Short { get; set; }
}

/// <summary>The delivery values the shop saved in Chitrio Commerce. Null = that value was never saved.</summary>
public sealed class WaDeliveryFacts
{
    public string SelfDeliveryPincodes { get; set; }
    public decimal? SelfDeliveryFee { get; set; }
    public int? SelfDeliveryDays { get; set; }
    public bool? DeliverAllIndia { get; set; }
    public decimal? AllIndiaFee { get; set; }
    public int? AllIndiaDaysMin { get; set; }
    public int? AllIndiaDaysMax { get; set; }
    public decimal? FreeDeliveryAbove { get; set; }
    /// <summary>The shop's own courier account is connected (delivery outside the own-delivery list goes by courier).</summary>
    public bool Courier { get; set; }
    /// <summary>The buyer pays the courier's live rate (shown at checkout), not the fixed fee.</summary>
    public bool CourierLiveRates { get; set; }
    public bool? AllowPickup { get; set; }
}

/// <summary>
/// The catalogue body for POST /api/StoreWa/catalog: shop, currency, facts the shop really configured, and its products.
/// Chitrio answers buyers' WhatsApp questions ONLY from this, so nothing here is guessed: unknown values are left out.
/// No customer data. Pure code (no Smartstore types), unit tested.
/// </summary>
public static class WaCatalog
{
    public const int MaxProducts = 300, ShortMax = 200, FactMax = 500;
    /// <summary>The same catalogue is sent again after this long, and a "not switched on" answer is not asked again before.</summary>
    public static readonly TimeSpan Repush = TimeSpan.FromHours(6);

    static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false };

    /// <summary>
    /// The JSON body. Stable for the same input (facts in key order, products in the given order, at most
    /// <see cref="MaxProducts"/>), so its hash only changes when the catalogue really changed.
    /// </summary>
    public static string Json(string shopName, string shopUrl, string lang, string currency,
        IEnumerable<KeyValuePair<string, string>> facts, IEnumerable<WaCatalogProduct> products)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteStartObject("shop");
            w.WriteString("name", (shopName ?? "").Trim());
            w.WriteString("url", (shopUrl ?? "").Trim().TrimEnd('/') + "/");
            w.WriteString("lang", lang == "hi" ? "hi" : "en");
            w.WriteEndObject();
            w.WriteString("currency", string.IsNullOrWhiteSpace(currency) ? "INR" : currency.Trim().ToUpperInvariant());

            w.WriteStartObject("facts");
            foreach (var f in (facts ?? Array.Empty<KeyValuePair<string, string>>())
                .Where(f => !string.IsNullOrWhiteSpace(f.Key) && !string.IsNullOrWhiteSpace(f.Value))
                .GroupBy(f => f.Key.Trim(), StringComparer.Ordinal).Select(g => g.First()).OrderBy(f => f.Key.Trim(), StringComparer.Ordinal))
            {
                w.WriteString(f.Key.Trim(), Cut(OneLine(f.Value), FactMax));
            }
            w.WriteEndObject();

            w.WriteStartArray("products");
            foreach (var p in (products ?? Array.Empty<WaCatalogProduct>()).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Price)).Take(MaxProducts))
            {
                w.WriteStartObject();
                w.WriteString("id", p.Id.ToString(CultureInfo.InvariantCulture));
                w.WriteString("name", p.Name.Trim());
                if (!string.IsNullOrWhiteSpace(p.NameHi) && p.NameHi.Trim() != p.Name.Trim()) w.WriteString("name_hi", p.NameHi.Trim());
                w.WriteString("price", p.Price.Trim());
                if (!string.IsNullOrWhiteSpace(p.OldPrice) && p.OldPrice.Trim() != p.Price.Trim()) w.WriteString("old_price", p.OldPrice.Trim());
                w.WriteBoolean("in_stock", p.InStock);
                if (p.Stock is int n) w.WriteNumber("stock", Math.Max(0, n));
                if (!string.IsNullOrWhiteSpace(p.Category)) w.WriteString("category", p.Category.Trim());
                if (!string.IsNullOrWhiteSpace(p.Unit)) w.WriteString("unit", p.Unit.Trim());
                if (!string.IsNullOrWhiteSpace(p.Url)) w.WriteString("url", p.Url.Trim());
                var s = Plain(p.Short, ShortMax);
                if (s.Length > 0) w.WriteString("short", s);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>SHA-256 of the body, lower-case hex.</summary>
    public static string Hash(string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json ?? ""))).ToLowerInvariant();

    /// <summary>
    /// Push now? Yes when the catalogue changed since the last good push, or that push is older than <see cref="Repush"/>.
    /// Never while <paramref name="holdUntilUtc"/> is in the future (Chitrio said the feature is not switched on for this shop).
    /// </summary>
    public static bool ShouldPush(string hash, string lastHash, DateTime? lastPushUtc, DateTime? holdUntilUtc, DateTime utcNow)
    {
        if (holdUntilUtc is DateTime hold && hold > utcNow) return false;
        if (lastPushUtc == null || string.IsNullOrEmpty(lastHash)) return true;
        if (!string.Equals(hash, lastHash, StringComparison.Ordinal)) return true;
        return utcNow - lastPushUtc.Value >= Repush;
    }

    /// <summary>
    /// Is the product available by the store's own stock rule?
    /// Not counted: yes. Counted on the product: pieces left, or orders below zero allowed.
    /// Counted per variant: at least one active variant with pieces left or with orders below zero allowed.
    /// </summary>
    /// <param name="mode">0 = not counted, 1 = counted on the product, 2 = counted per variant.</param>
    /// <param name="variants">Active variants only: pieces and "orders below zero allowed".</param>
    /// <returns>Availability, and the counted pieces (null when not counted or when orders below zero are allowed).</returns>
    public static (bool InStock, int? Stock) Stock(int mode, int quantity, bool backorders, bool buyButtonOff, IReadOnlyCollection<(int Quantity, bool AllowOutOfStock)> variants)
    {
        (bool InStock, int? Stock) r;
        switch (mode)
        {
            case 1:
                r = quantity > 0 ? (true, quantity) : backorders ? (true, null) : (false, 0);
                break;
            case 2:
                var v = variants ?? Array.Empty<(int, bool)>();
                bool any = v.Any(x => x.Quantity > 0 || x.AllowOutOfStock);
                bool open = v.Any(x => x.AllowOutOfStock);
                r = (any, any ? (open ? null : v.Where(x => x.Quantity > 0).Sum(x => x.Quantity)) : 0);
                break;
            default:
                r = (true, null);
                break;
        }
        // "Buy" switched off on the product (the store does that itself at the low-stock mark): it cannot be ordered now.
        return buyButtonOff ? (false, r.Stock) : r;
    }

    /// <summary>"500 g" from the product's pack size (amount + measure unit), or null.</summary>
    public static string Unit(decimal? amount, string measureUnit)
    {
        if (amount is not decimal a || a <= 0 || string.IsNullOrWhiteSpace(measureUnit)) return null;
        return a.ToString("0.###", CultureInfo.InvariantCulture) + " " + measureUnit.Trim();
    }

    /// <summary>The announcement bar text ("a|b|c") as one plain line, or null.</summary>
    public static string Announcement(string pipeSeparated)
    {
        var parts = (pipeSeparated ?? "").Split(new[] { '|', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => Plain(x, 200)).Where(x => x.Length > 0).ToList();
        return parts.Count == 0 ? null : string.Join(". ", parts.Select(x => x.TrimEnd('.', '।', ' ')));
    }

    /// <summary>
    /// One readable sentence group about delivery, built only from values the shop saved. Null when nothing is known.
    /// </summary>
    public static string Delivery(WaDeliveryFacts d, Func<decimal, string> money)
    {
        if (d == null) return null;
        var parts = new List<string>();
        string Fee(decimal v) => v <= 0 ? "free" : money(v);
        string Days(int a, int b) => b > a ? $"{a} to {b} days" : a <= 0 ? "same day" : a == 1 ? "1 day" : $"{a} days";

        var areas = new List<string>();
        foreach (var raw in (d.SelfDeliveryPincodes ?? "").Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var seg = line.Split('|');
            var pins = string.Join(", ", seg[0].Split(new[] { ',', ' ', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries));
            if (pins.Length == 0) continue;
            decimal? fee = d.SelfDeliveryFee; int? days = d.SelfDeliveryDays; string name = null;
            foreach (var kvRaw in seg.Skip(1))
            {
                var kv = kvRaw.Split('=', 2);
                if (kv.Length != 2) continue;
                var v = kv[1].Trim();
                switch (kv[0].Trim().ToLowerInvariant())
                {
                    case "fee": if (decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var f) && f >= 0) fee = f; break;
                    case "days": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= 60) days = n; break;
                    case "name": name = v; break;
                }
            }
            var what = string.IsNullOrWhiteSpace(name) ? "pincode " + pins : $"{name.Trim()} (pincode {pins})";
            var extra = new List<string>();
            if (fee is decimal fv) extra.Add(Fee(fv));
            if (days is int dv) extra.Add(Days(dv, dv));
            areas.Add(extra.Count > 0 ? $"{what}: {string.Join(", ", extra)}" : what);
        }
        if (areas.Count > 0)
        {
            const int show = 8;
            parts.Add("Own delivery to " + string.Join("; ", areas.Take(show)) + (areas.Count > show ? $"; and {areas.Count - show} more areas" : "") + ".");
        }

        if (d.Courier && d.CourierLiveRates)
            parts.Add((areas.Count > 0 ? "Other pincodes" : "Delivery") + " by courier: the delivery charge for the buyer's pincode is shown at checkout.");
        else if (d.Courier && d.AllIndiaFee is decimal cf)
            parts.Add((areas.Count > 0 ? "Other pincodes" : "Delivery") + $" by courier: {Fee(cf)}.");
        else if (d.DeliverAllIndia == true && d.AllIndiaFee is decimal af)
        {
            var when = d.AllIndiaDaysMin is int a && d.AllIndiaDaysMax is int b ? ", " + Days(a, Math.Max(a, b)) : "";
            parts.Add((areas.Count > 0 ? "Other pincodes in India" : "Delivery across India") + $": {Fee(af)}{when}.");
        }
        else if (d.DeliverAllIndia == false && !d.Courier && areas.Count > 0)
            parts.Add("No delivery to other pincodes.");

        if (parts.Count == 0) return null;
        if (d.FreeDeliveryAbove is decimal free && free > 0) parts.Add($"Free delivery on orders of {money(free)} or more.");
        if (d.AllowPickup == true) parts.Add("Pickup from the shop is possible.");
        return string.Join(" ", parts);
    }

    static readonly Regex Tags = new("<[^>]*>", RegexOptions.Compiled), Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Plain one-line text from HTML or text, at most <paramref name="max"/> characters (cut at a word, with "…").</summary>
    public static string Plain(string html, int max)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        return Cut(OneLine(WebUtility.HtmlDecode(Tags.Replace(html, " "))), max);
    }

    static string OneLine(string s) => Spaces.Replace(s ?? "", " ").Trim();

    static string Cut(string s, int max)
    {
        if (s.Length <= max) return s;
        var cut = s[..(max - 1)];
        int sp = cut.LastIndexOf(' ');
        if (sp > max / 2) cut = cut[..sp];
        // Never end on half of a surrogate pair.
        if (cut.Length > 0 && char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        return cut.TrimEnd(' ', ',', ';', ':', '-') + "…";
    }
}
