using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Chitrio.Commerce.Core;

public static class Pincode
{
    public static string Normalize(string pin) => new string((pin ?? "").Where(char.IsDigit).ToArray());

    /// <summary>Six digits, first digit 1-9 (Indian PIN).</summary>
    public static bool IsValid(string pin)
    {
        var p = Normalize(pin);
        return p.Length == 6 && p[0] != '0' && (pin ?? "").Trim().Length <= 7;
    }

    // 3-digit prefix overrides, then 2-digit ranges. A best guess good enough to pre-fill the state; the address form stays editable.
    static readonly Dictionary<string, string> Prefix3 = new()
    {
        ["160"] = "CH", ["194"] = "LA", ["246"] = "UT", ["248"] = "UT", ["249"] = "UT", ["263"] = "UT",
        ["403"] = "GA", ["605"] = "PY", ["737"] = "SK", ["744"] = "AN",
        ["790"] = "AR", ["791"] = "AR", ["792"] = "AR", ["793"] = "ML", ["794"] = "ML", ["795"] = "MN", ["796"] = "MZ",
        ["797"] = "NL", ["798"] = "NL", ["799"] = "TR",
        ["814"] = "JH", ["815"] = "JH", ["816"] = "JH", ["825"] = "JH", ["826"] = "JH", ["827"] = "JH", ["828"] = "JH",
        ["829"] = "JH", ["831"] = "JH", ["832"] = "JH", ["833"] = "JH", ["834"] = "JH", ["835"] = "JH",
    };

    public static string StateAbbrGuess(string pin)
    {
        var p = Normalize(pin);
        if (p.Length != 6) return null;
        if (Prefix3.TryGetValue(p.Substring(0, 3), out var s)) return s;
        int two = int.Parse(p.Substring(0, 2), CultureInfo.InvariantCulture);
        return two switch
        {
            11 => "DL",
            12 or 13 => "HR",
            14 or 15 or 16 => "PB",
            17 => "HP",
            18 or 19 => "JK",
            >= 20 and <= 28 => "UP",
            >= 30 and <= 34 => "RJ",
            >= 36 and <= 39 => "GJ",
            >= 40 and <= 44 => "MH",
            >= 45 and <= 48 => "MP",
            49 => "CT",
            50 => "TG",
            >= 51 and <= 53 => "AP",
            >= 56 and <= 59 => "KA",
            >= 60 and <= 64 => "TN",
            >= 67 and <= 69 => "KL",
            >= 70 and <= 74 => "WB",
            >= 75 and <= 77 => "OR",
            78 => "AS",
            >= 80 and <= 85 => "BR",
            _ => null
        };
    }
}

/// <summary>
/// One line of the owner's "we deliver ourselves" list. Examples:
///   302001-302039, 302040, 3021*
///   302001-302099 | fee=40 | days=1 | cod=no | name=Jaipur city
/// Values not given on the line come from the shop defaults.
/// </summary>
public class PincodeRule
{
    public List<(int From, int To)> Ranges { get; } = new();
    public List<string> Prefixes { get; } = new();
    public decimal? Fee { get; set; }
    public int? Days { get; set; }
    public bool? Cod { get; set; }
    public string Name { get; set; }

    public bool Matches(string pin)
    {
        var p = Pincode.Normalize(pin);
        if (p.Length != 6) return false;
        int n = int.Parse(p, CultureInfo.InvariantCulture);
        return Ranges.Any(r => n >= r.From && n <= r.To) || Prefixes.Any(x => p.StartsWith(x, StringComparison.Ordinal));
    }
}

public static class PincodeRules
{
    public static List<PincodeRule> Parse(string text, out List<string> errors)
    {
        errors = new List<string>();
        var rules = new List<PincodeRule>();
        foreach (var raw in (text ?? "").Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var parts = line.Split('|');
            var rule = new PincodeRule();
            foreach (var tok in parts[0].Split(new[] { ',', ' ', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var t = tok.Trim();
                if (t.EndsWith("*"))
                {
                    var pre = t.TrimEnd('*');
                    if (pre.Length is >= 1 and <= 5 && pre.All(char.IsDigit)) rule.Prefixes.Add(pre); else errors.Add(t);
                }
                else if (t.Contains('-'))
                {
                    var ab = t.Split('-');
                    if (ab.Length == 2 && Pincode.IsValid(ab[0]) && Pincode.IsValid(ab[1]))
                    {
                        int a = int.Parse(ab[0]), b = int.Parse(ab[1]);
                        rule.Ranges.Add((Math.Min(a, b), Math.Max(a, b)));
                    }
                    else errors.Add(t);
                }
                else if (Pincode.IsValid(t))
                {
                    int a = int.Parse(t);
                    rule.Ranges.Add((a, a));
                }
                else errors.Add(t);
            }
            for (int i = 1; i < parts.Length; i++)
            {
                var kv = parts[i].Split('=', 2);
                if (kv.Length != 2) continue;
                var k = kv[0].Trim().ToLowerInvariant();
                var v = kv[1].Trim();
                switch (k)
                {
                    case "fee": if (decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var f) && f >= 0) rule.Fee = f; else errors.Add(parts[i].Trim()); break;
                    case "days": if (int.TryParse(v, out var d) && d >= 0 && d <= 60) rule.Days = d; else errors.Add(parts[i].Trim()); break;
                    case "cod": rule.Cod = v.ToLowerInvariant() is "yes" or "y" or "true" or "1" or "haan"; break;
                    case "name": rule.Name = v; break;
                }
            }
            if (rule.Ranges.Count > 0 || rule.Prefixes.Count > 0) rules.Add(rule);
        }
        return rules;
    }

    public static PincodeRule Find(IEnumerable<PincodeRule> rules, string pin) => rules?.FirstOrDefault(r => r.Matches(pin));
}

public enum DeliveryMode { None, SelfDelivery, Courier, AllIndia }

public class DeliveryQuote
{
    public string Pincode { get; set; }
    public bool Valid { get; set; }
    public bool Serviceable { get; set; }
    public DeliveryMode Mode { get; set; }
    public decimal Fee { get; set; }
    public int DaysMin { get; set; }
    public int DaysMax { get; set; }
    public bool Cod { get; set; }
    public string AreaName { get; set; }
    public string City { get; set; }
    public string StateAbbr { get; set; }
    public string StateCode { get; set; }
    public string Courier { get; set; }
}

public class DeliveryDefaults
{
    public string SelfDeliveryPincodes { get; set; }
    public decimal SelfDeliveryFee { get; set; }
    public int SelfDeliveryDays { get; set; } = 1;
    public bool SelfDeliveryCod { get; set; } = true;
    public bool DeliverAllIndia { get; set; } = true;
    public decimal AllIndiaFee { get; set; } = 60;
    public int AllIndiaDaysMin { get; set; } = 3;
    public int AllIndiaDaysMax { get; set; } = 7;
    public bool AllIndiaCod { get; set; } = true;
    public int HandlingDays { get; set; } = 1;
    public decimal FreeDeliveryAbove { get; set; }
}

public class CourierQuote
{
    public bool Available { get; set; }
    public decimal Rate { get; set; }
    public int Days { get; set; }
    public bool Cod { get; set; }
    public string Courier { get; set; }
    public string City { get; set; }
    public string State { get; set; }
}

public static class DeliveryPlanner
{
    /// <summary>Self-delivery list first, then the courier answer (if any), then the "all India" default.</summary>
    public static DeliveryQuote Plan(string pin, DeliveryDefaults d, CourierQuote courier, decimal cartSubtotal = 0)
    {
        var p = Pincode.Normalize(pin);
        var q = new DeliveryQuote { Pincode = p, Valid = Pincode.IsValid(pin) };
        if (!q.Valid) return q;
        q.StateAbbr = Pincode.StateAbbrGuess(p);
        q.StateCode = GstStates.CodeFromAbbr(q.StateAbbr);

        var rule = PincodeRules.Find(PincodeRules.Parse(d.SelfDeliveryPincodes, out _), p);
        if (rule != null)
        {
            q.Serviceable = true;
            q.Mode = DeliveryMode.SelfDelivery;
            q.Fee = rule.Fee ?? d.SelfDeliveryFee;
            q.DaysMin = q.DaysMax = rule.Days ?? d.SelfDeliveryDays;
            q.Cod = rule.Cod ?? d.SelfDeliveryCod;
            q.AreaName = rule.Name;
        }
        else if (courier != null && courier.Available)
        {
            q.Serviceable = true;
            q.Mode = DeliveryMode.Courier;
            q.Fee = courier.Rate;
            q.DaysMin = Math.Max(1, courier.Days) + d.HandlingDays;
            q.DaysMax = q.DaysMin + 1;
            q.Cod = courier.Cod;
            q.Courier = courier.Courier;
            q.City = courier.City;
        }
        else if (courier == null && d.DeliverAllIndia)
        {
            q.Serviceable = true;
            q.Mode = DeliveryMode.AllIndia;
            q.Fee = d.AllIndiaFee;
            q.DaysMin = d.AllIndiaDaysMin;
            q.DaysMax = Math.Max(d.AllIndiaDaysMin, d.AllIndiaDaysMax);
            q.Cod = d.AllIndiaCod;
        }

        if (q.Serviceable && d.FreeDeliveryAbove > 0 && cartSubtotal >= d.FreeDeliveryAbove) q.Fee = 0;
        if (courier != null && !string.IsNullOrEmpty(courier.State))
        {
            var code = GstStates.CodeFromAbbr(courier.State);
            if (code != null) { q.StateCode = code; q.StateAbbr = GstStates.AbbrFromCode(code); }
        }
        return q;
    }

    /// <summary>Delivery date text from today (IST). Sundays are skipped for courier days.</summary>
    public static DateTime AddWorkingDays(DateTime start, int days)
    {
        var d = start.Date;
        int added = 0;
        while (added < days)
        {
            d = d.AddDays(1);
            if (d.DayOfWeek != DayOfWeek.Sunday) added++;
        }
        return d;
    }
}

public static class CodRules
{
    /// <summary>Returns null when COD is allowed, else a short reason key.</summary>
    public static string Check(decimal orderTotal, decimal minTotal, decimal maxTotal, DeliveryQuote quote)
    {
        if (maxTotal > 0 && orderTotal > maxTotal) return "over-limit";
        if (minTotal > 0 && orderTotal < minTotal) return "under-minimum";
        if (quote != null && quote.Valid && (!quote.Serviceable || !quote.Cod)) return "pincode";
        return null;
    }

    public static string NewToken() => Guid.NewGuid().ToString("N").Substring(0, 16);
}

public static class Upi
{
    /// <summary>name@bank, 2-256 chars, handle letters only.</summary>
    public static bool IsValidVpa(string vpa)
    {
        var v = (vpa ?? "").Trim();
        var i = v.IndexOf('@');
        if (i < 2 || i != v.LastIndexOf('@') || i == v.Length - 1 || v.Length > 256) return false;
        var user = v.Substring(0, i);
        var handle = v.Substring(i + 1);
        return user.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_') && handle.All(char.IsLetter);
    }

    /// <summary>upi://pay link used by the QR code and the "open UPI app" button (NPCI deep link spec).</summary>
    public static string PayLink(string vpa, string payeeName, decimal amount, string note, string txnRef = null)
    {
        static string E(string s) => Uri.EscapeDataString(s ?? "");
        var link = $"upi://pay?pa={E(vpa.Trim())}&pn={E((payeeName ?? "").Trim())}&am={amount.ToString("0.00", CultureInfo.InvariantCulture)}&cu=INR";
        if (!string.IsNullOrWhiteSpace(note)) link += "&tn=" + E(note.Length > 50 ? note.Substring(0, 50) : note);
        if (!string.IsNullOrWhiteSpace(txnRef)) link += "&tr=" + E(txnRef);
        return link;
    }

    /// <summary>UPI reference (UTR / RRN) is 12 digits.</summary>
    public static bool IsValidUtr(string utr)
    {
        var u = (utr ?? "").Trim();
        return u.Length == 12 && u.All(char.IsDigit);
    }
}
