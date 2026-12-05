using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Chitrio.Commerce.Core;

/// <summary>GST state codes (first two digits of a GSTIN) and the store's state abbreviations.</summary>
public static class GstStates
{
    // code, abbreviation (as in the store's StateProvince table), name
    static readonly (string Code, string Abbr, string Name)[] All =
    {
        ("01","JK","Jammu and Kashmir"), ("02","HP","Himachal Pradesh"), ("03","PB","Punjab"), ("04","CH","Chandigarh"),
        ("05","UT","Uttarakhand"), ("06","HR","Haryana"), ("07","DL","Delhi"), ("08","RJ","Rajasthan"), ("09","UP","Uttar Pradesh"),
        ("10","BR","Bihar"), ("11","SK","Sikkim"), ("12","AR","Arunachal Pradesh"), ("13","NL","Nagaland"), ("14","MN","Manipur"),
        ("15","MZ","Mizoram"), ("16","TR","Tripura"), ("17","ML","Meghalaya"), ("18","AS","Assam"), ("19","WB","West Bengal"),
        ("20","JH","Jharkhand"), ("21","OR","Odisha"), ("22","CT","Chhattisgarh"), ("23","MP","Madhya Pradesh"), ("24","GJ","Gujarat"),
        ("26","DH","Dadra and Nagar Haveli and Daman and Diu"), ("27","MH","Maharashtra"), ("29","KA","Karnataka"), ("30","GA","Goa"),
        ("31","LD","Lakshadweep"), ("32","KL","Kerala"), ("33","TN","Tamil Nadu"), ("34","PY","Puducherry"),
        ("35","AN","Andaman and Nicobar Islands"), ("36","TG","Telangana"), ("37","AP","Andhra Pradesh"), ("38","LA","Ladakh"),
        ("97","OT","Other Territory"),
    };

    static readonly Dictionary<string, string> AliasToAbbr = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TS"] = "TG", ["UK"] = "UT", ["CG"] = "CT", ["OD"] = "OR", ["DD"] = "DH", ["DN"] = "DH", ["PDY"] = "PY", ["Orissa"] = "OR",
        ["Pondicherry"] = "PY", ["NCT of Delhi"] = "DL", ["New Delhi"] = "DL", ["Uttaranchal"] = "UT",
    };

    public static string CodeFromAbbr(string abbrOrName)
    {
        if (string.IsNullOrWhiteSpace(abbrOrName)) return null;
        var s = abbrOrName.Trim();
        if (AliasToAbbr.TryGetValue(s, out var a)) s = a;
        foreach (var x in All)
            if (x.Abbr.Equals(s, StringComparison.OrdinalIgnoreCase) || x.Name.Equals(s, StringComparison.OrdinalIgnoreCase) || x.Code == s)
                return x.Code;
        return null;
    }

    public static string NameFromCode(string code) => All.FirstOrDefault(x => x.Code == code).Name;
    public static string AbbrFromCode(string code) => All.FirstOrDefault(x => x.Code == code).Abbr;
}

public static class Gstin
{
    const string Chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    public static string Normalize(string gstin) => (gstin ?? "").Trim().Replace(" ", "").ToUpperInvariant();

    /// <summary>15 chars: 2-digit state code, 10-char PAN, entity no, 'Z' (usually), checksum (base-36 mod).</summary>
    public static bool IsValid(string gstin)
    {
        var g = Normalize(gstin);
        if (g.Length != 15) return false;
        if (GstStates.NameFromCode(g.Substring(0, 2)) == null) return false;
        // PAN shape: 5 letters, 4 digits, 1 letter
        for (int i = 2; i < 7; i++) if (!char.IsLetter(g[i])) return false;
        for (int i = 7; i < 11; i++) if (!char.IsDigit(g[i])) return false;
        if (!char.IsLetter(g[11])) return false;
        foreach (var c in g) if (Chars.IndexOf(c) < 0) return false;
        return g[14] == CheckChar(g.Substring(0, 14));
    }

    public static char CheckChar(string first14)
    {
        int sum = 0;
        for (int i = 0; i < 14; i++)
        {
            int v = Chars.IndexOf(first14[i]);
            int p = v * (i % 2 == 0 ? 1 : 2);
            sum += p / 36 + p % 36;
        }
        return Chars[(36 - sum % 36) % 36];
    }

    public static string StateCode(string gstin)
    {
        var g = Normalize(gstin);
        return g.Length >= 2 && GstStates.NameFromCode(g.Substring(0, 2)) != null ? g.Substring(0, 2) : null;
    }
}

public enum GstDocType { TaxInvoice, BillOfSupply }

public class GstLineInput
{
    public string Description { get; set; }
    public string Hsn { get; set; }
    public decimal Quantity { get; set; } = 1;
    public string Unit { get; set; } = "NOS";
    /// <summary>Line value before tax (after any item discount), as the store recorded it.</summary>
    public decimal TaxableValue { get; set; }
    /// <summary>GST rate in percent, e.g. 5 or 18.</summary>
    public decimal RatePercent { get; set; }
    /// <summary>Line value including tax, as the store recorded it. Used for the final total.</summary>
    public decimal GrossValue { get; set; }
    public bool IsCharge { get; set; }
}

public class GstLine
{
    public int No { get; set; }
    public string Description { get; set; }
    public string Hsn { get; set; }
    public decimal Quantity { get; set; }
    public string Unit { get; set; }
    public decimal Rate { get; set; }
    public decimal Taxable { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Igst { get; set; }
    public decimal Total { get; set; }
}

public class GstRateSummary
{
    public decimal Rate { get; set; }
    public string Hsn { get; set; }
    public decimal Taxable { get; set; }
    public decimal Cgst { get; set; }
    public decimal Sgst { get; set; }
    public decimal Igst { get; set; }
}

public class GstInvoiceResult
{
    public GstDocType DocType { get; set; }
    public bool IsInterState { get; set; }
    public List<GstLine> Lines { get; } = new();
    public List<GstRateSummary> HsnSummary { get; } = new();
    public decimal TotalTaxable { get; set; }
    public decimal TotalCgst { get; set; }
    public decimal TotalSgst { get; set; }
    public decimal TotalIgst { get; set; }
    public decimal TotalTax => TotalCgst + TotalSgst + TotalIgst;
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }
    public string AmountInWords { get; set; }
}

/// <summary>
/// Splits recorded line values into taxable value + CGST/SGST (same state) or IGST (other state).
/// Bill of Supply (shop not registered or composition): no tax columns, total = gross values.
/// The grand total is forced to equal <paramref name="orderTotal"/>; any paise difference goes to "Round off".
/// </summary>
public static class GstCalculator
{
    public static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    public static GstInvoiceResult Compute(IEnumerable<GstLineInput> inputs, GstDocType docType, string shopStateCode, string placeOfSupplyCode,
        decimal orderDiscountGross, decimal orderTotal)
    {
        var res = new GstInvoiceResult { DocType = docType };
        var list = inputs.Where(x => x != null && (x.GrossValue != 0 || x.TaxableValue != 0)).ToList();
        res.IsInterState = docType == GstDocType.TaxInvoice && !string.IsNullOrEmpty(shopStateCode) && !string.IsNullOrEmpty(placeOfSupplyCode)
            && shopStateCode != placeOfSupplyCode;

        // Order-level discount (incl. tax) is spread over the goods lines in proportion to their gross value.
        var goodsGross = list.Where(x => !x.IsCharge).Sum(x => x.GrossValue);
        decimal discountLeft = Math.Max(0, orderDiscountGross);
        var goods = list.Where(x => !x.IsCharge).ToList();

        int no = 0;
        foreach (var x in list)
        {
            decimal gross = x.GrossValue, taxable = x.TaxableValue;
            if (!x.IsCharge && discountLeft > 0 && goodsGross > 0)
            {
                var share = x == goods.Last() ? discountLeft : R2(orderDiscountGross * x.GrossValue / goodsGross);
                share = Math.Min(share, discountLeft);
                discountLeft -= share;
                var factor = gross == 0 ? 0 : (gross - share) / gross;
                gross -= share;
                taxable = taxable * factor;
            }

            var line = new GstLine
            {
                No = ++no, Description = x.Description, Hsn = x.Hsn, Quantity = x.Quantity, Unit = x.Unit,
            };

            if (docType == GstDocType.BillOfSupply)
            {
                line.Rate = 0;
                line.Taxable = R2(gross);
                line.Total = line.Taxable;
            }
            else
            {
                line.Rate = x.RatePercent;
                // Recompute taxable from gross when the store priced incl. tax so that taxable + tax == gross exactly.
                var tax = R2(gross - taxable);
                line.Taxable = R2(gross - tax);
                if (res.IsInterState)
                {
                    line.Igst = tax;
                }
                else
                {
                    line.Cgst = R2(tax / 2);
                    line.Sgst = tax - line.Cgst;
                }
                line.Total = line.Taxable + line.Cgst + line.Sgst + line.Igst;
            }
            res.Lines.Add(line);
        }

        foreach (var g in res.Lines.GroupBy(l => new { l.Hsn, l.Rate }).OrderBy(g => g.Key.Rate))
        {
            res.HsnSummary.Add(new GstRateSummary
            {
                Hsn = g.Key.Hsn, Rate = g.Key.Rate, Taxable = g.Sum(l => l.Taxable),
                Cgst = g.Sum(l => l.Cgst), Sgst = g.Sum(l => l.Sgst), Igst = g.Sum(l => l.Igst)
            });
        }

        res.TotalTaxable = res.Lines.Sum(l => l.Taxable);
        res.TotalCgst = res.Lines.Sum(l => l.Cgst);
        res.TotalSgst = res.Lines.Sum(l => l.Sgst);
        res.TotalIgst = res.Lines.Sum(l => l.Igst);
        var computed = res.TotalTaxable + res.TotalTax;
        res.GrandTotal = R2(orderTotal);
        res.RoundOff = res.GrandTotal - computed;
        res.AmountInWords = IndianWords.Rupees(res.GrandTotal);
        return res;
    }
}

/// <summary>Amount in words with the Indian system (thousand, lakh, crore).</summary>
public static class IndianWords
{
    static readonly string[] Ones = { "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten",
        "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen" };
    static readonly string[] Tens = { "", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety" };

    public static string Rupees(decimal amount)
    {
        amount = Math.Round(Math.Abs(amount), 2, MidpointRounding.AwayFromZero);
        long rupees = (long)Math.Floor(amount);
        int paise = (int)((amount - rupees) * 100);
        var sb = new StringBuilder("Rupees ").Append(Number(rupees));
        if (paise > 0) sb.Append(" and ").Append(Number(paise)).Append(" Paise");
        return sb.Append(" Only").ToString();
    }

    public static string Number(long n)
    {
        if (n < 20) return Ones[n];
        var parts = new List<string>();
        long crore = n / 10000000; n %= 10000000;
        long lakh = n / 100000; n %= 100000;
        long thousand = n / 1000; n %= 1000;
        long hundred = n / 100; n %= 100;
        if (crore > 0) parts.Add(Number(crore) + " Crore");
        if (lakh > 0) parts.Add(Below100(lakh) + " Lakh");
        if (thousand > 0) parts.Add(Below100(thousand) + " Thousand");
        if (hundred > 0) parts.Add(Ones[hundred] + " Hundred");
        if (n > 0) parts.Add(Below100(n));
        return string.Join(" ", parts);
    }

    static string Below100(long n) => n < 20 ? Ones[n] : Tens[n / 10] + (n % 10 > 0 ? " " + Ones[n % 10] : "");
}

public static class FinancialYear
{
    /// <summary>Indian FY runs 1 April to 31 March. 5 Dec 2026 = "2026-27".</summary>
    public static string Of(DateTime date)
    {
        int start = date.Month >= 4 ? date.Year : date.Year - 1;
        return $"{start}-{(start + 1) % 100:00}";
    }

    public static string InvoiceNumber(string prefix, DateTime date, int seq)
        => $"{(string.IsNullOrWhiteSpace(prefix) ? "INV" : prefix.Trim())}/{Of(date)}/{seq:0000}";

    public static DateTime ToIst(DateTime utc) => utc.AddHours(5.5);
}

/// <summary>Maps "Category name = HSN" lines and per-product values to an HSN code.</summary>
public static class HsnResolver
{
    public static Dictionary<string, string> ParseMap(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            var i = line.IndexOf('=');
            if (i <= 0) continue;
            var k = line.Substring(0, i).Trim();
            var v = line.Substring(i + 1).Trim();
            if (k.Length > 0 && IsHsn(v)) d[k] = v;
        }
        return d;
    }

    public static bool IsHsn(string v)
    {
        v = (v ?? "").Trim();
        return v.Length is >= 4 and <= 8 && v.All(char.IsDigit);
    }

    public static string Resolve(string productValue, IEnumerable<string> categoryKeys, IDictionary<string, string> map, string fallback)
    {
        if (IsHsn(productValue)) return productValue.Trim();
        foreach (var k in categoryKeys ?? Enumerable.Empty<string>())
            if (k != null && map != null && map.TryGetValue(k, out var v)) return v;
        return IsHsn(fallback) ? fallback.Trim() : null;
    }
}

public static class Money
{
    static readonly CultureInfo InCulture = CultureInfo.GetCultureInfo("en-IN");
    public static string Inr(decimal v) => "₹" + v.ToString("#,##0.00", InCulture);
}
