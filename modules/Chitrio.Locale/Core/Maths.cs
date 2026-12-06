using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Chitrio.Locale.Core;

/// <summary>Tax sums the way the shop shows them. Money is rounded to cents, half away from zero.</summary>
public static class TaxMath
{
    public static decimal Round(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    /// <summary>Prices WITHOUT tax (US, Canada): tax is added on top.</summary>
    public static (decimal Net, decimal Tax, decimal Gross) AddOnTop(decimal net, decimal ratePercent)
    {
        var tax = Round(net * ratePercent / 100m);
        return (net, tax, net + tax);
    }

    /// <summary>Prices WITH tax (UAE): the tax part is taken out of the shown price.</summary>
    public static (decimal Net, decimal Tax, decimal Gross) TakeOut(decimal gross, decimal ratePercent)
    {
        var net = Round(gross / (1m + ratePercent / 100m));
        return (net, gross - net, gross);
    }

    /// <summary>The rate for a state: its own row first, then the "all states" row (*), else 0.</summary>
    public static decimal RateFor(IEnumerable<PackRate> rows, string state)
    {
        var list = (rows ?? Enumerable.Empty<PackRate>()).ToList();
        var own = list.FirstOrDefault(x => string.Equals(x.State, state, StringComparison.OrdinalIgnoreCase));
        if (own != null) return own.Rate;
        return list.FirstOrDefault(x => x.State == "*")?.Rate ?? 0m;
    }

    /// <summary>Reads what an owner typed: "8.25", "8.25%", "8,25". Null when it is not a rate between 0 and 30 with up to 4 decimals.</summary>
    public static decimal? ParseRate(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = input.Trim().TrimEnd('%').Trim().Replace(',', '.');
        if (!decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
        if (v < 0 || v > PackParser.MaxRate) return null;
        if (decimal.Round(v, 4) != v) return null;
        return v;
    }
}

public sealed class WeightBand { public decimal UpTo { get; set; } public decimal Price { get; set; } }

public static class ShippingMath
{
    /// <summary>Flat rate; free when the order is ABOVE the limit (the same rule the shop applies). 0 = no free limit.</summary>
    public static decimal Flat(decimal subtotal, decimal flatRate, decimal freeAbove)
        => freeAbove > 0 && subtotal > freeAbove ? 0m : Math.Max(0m, flatRate);

    /// <summary>Price by weight: the first band that holds the weight; heavier than every band = the last band's price.</summary>
    public static decimal ByWeight(decimal weight, IEnumerable<WeightBand> bands)
    {
        var list = CleanBands(bands);
        if (list.Count == 0) return 0m;
        foreach (var b in list) if (weight <= b.UpTo) return b.Price;
        return list[^1].Price;
    }

    /// <summary>Drops empty rows, sorts by weight, removes duplicates of the same limit (the last one wins).</summary>
    public static List<WeightBand> CleanBands(IEnumerable<WeightBand> bands)
        => (bands ?? Enumerable.Empty<WeightBand>())
            .Where(b => b != null && b.UpTo > 0 && b.Price >= 0)
            .GroupBy(b => b.UpTo).Select(g => g.Last())
            .OrderBy(b => b.UpTo).ToList();

    /// <summary>Money typed by an owner: "5", "5.50", "$5.50". Null when it is not an amount from 0 to 100000.</summary>
    public static decimal? ParseMoney(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = new string(input.Where(c => char.IsDigit(c) || c == '.' || c == ',').ToArray()).Replace(',', '.');
        if (s.Count(c => c == '.') > 1) return null;
        if (!decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
        if (v < 0 || v > 100000m) return null;
        return Math.Round(v, 2, MidpointRounding.AwayFromZero);
    }
}

/// <summary>Smartstore keeps one base unit and a ratio per unit ("how many of this unit make one base unit").</summary>
public static class UnitMath
{
    // grams per unit / millimetres per unit (exact definitions), so 1 lb is exactly 16 oz
    private static readonly Dictionary<string, decimal> Grams = new() { ["kg"] = 1000m, ["g"] = 1m, ["lb"] = 453.59237m, ["oz"] = 28.349523125m, ["l"] = 1000m, ["ml"] = 1m };
    private static readonly Dictionary<string, decimal> Millimetres = new() { ["cm"] = 10m, ["mm"] = 1m, ["m"] = 1000m, ["inch"] = 25.4m, ["ft"] = 304.8m };

    public static decimal? WeightRatio(string unit, string baseUnit) => Ratio(Grams, unit, baseUnit);
    public static decimal? LengthRatio(string unit, string baseUnit) => Ratio(Millimetres, unit, baseUnit);

    private static decimal? Ratio(Dictionary<string, decimal> table, string unit, string baseUnit)
    {
        if (unit == null || baseUnit == null || !table.TryGetValue(unit, out var u) || !table.TryGetValue(baseUnit, out var b)) return null;
        return Math.Round(b / u, 8, MidpointRounding.AwayFromZero);
    }
}

/// <summary>Legal page drafts: {{ShopName}} style placeholders.</summary>
public static class LegalText
{
    public static string Fill(string html, IDictionary<string, string> values)
    {
        if (string.IsNullOrEmpty(html)) return html ?? "";
        // Drafting notes (HTML comments) never reach the shop page.
        html = System.Text.RegularExpressions.Regex.Replace(html, @"<!--.*?-->\s*", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        foreach (var kv in values) html = html.Replace("{{" + kv.Key + "}}", System.Net.WebUtility.HtmlEncode(kv.Value ?? ""));
        return html;
    }

    public static string Marker(string country) => "<!--chitrio-legal:" + (country ?? "").ToLowerInvariant() + "-->";

    /// <summary>True when a page may be (re)written: empty, the stock placeholder, or one of our own drafts. An owner's own text is never replaced.</summary>
    public static bool MayOverwrite(string body)
        => string.IsNullOrWhiteSpace(body) || body.Length < 200 || body.Contains("<!--chitrio-legal:") || body.Contains("<!--chitrio-page-->") || body.Contains("Put your ");
}
