using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Chitrio.Commerce.Core;

/// <summary>
/// COD shield: an explainable risk score for one Cash on Delivery order. Plain rules with points, no black box.
/// Every signal comes from THIS shop's own data (its orders, its pincodes). Cross-shop signals, if ever needed,
/// belong to a Chitrio-side service, never in this public module.
/// </summary>
public static class CodRisk
{
    public const string Low = "low", Medium = "medium", High = "high";

    /// <summary>Score to level. Thresholds are the shop's (defaults 30 / 60).</summary>
    public static string Level(int score, int mediumAt = 30, int highAt = 60)
    {
        if (highAt <= 0) highAt = 60;
        if (mediumAt <= 0 || mediumAt > highAt) mediumAt = Math.Min(30, highAt);
        return score >= highAt ? High : score >= mediumAt ? Medium : Low;
    }

    public static CodRiskResult Score(CodRiskInput i, int mediumAt = 30, int highAt = 60)
    {
        var r = new List<CodReason>();
        void Add(string key, int pts, string en, string hi) => r.Add(new CodReason(key, pts, en, hi));

        // ---- buyer history (this shop only, matched by phone)
        if (i.DeliveredBefore > 0)
            Add("repeat", -Math.Min(30, 15 + 5 * i.DeliveredBefore), $"Repeat buyer: {i.DeliveredBefore} earlier order(s) delivered",
                $"पुराने ग्राहक: पहले {i.DeliveredBefore} ऑर्डर पहुँच चुके");
        else if (i.OrdersBefore == 0)
            Add("new", 15, "First order from this number", "इस नंबर से पहला ऑर्डर");

        if (i.RtoBefore > 0)
            Add("rto", Math.Min(60, 35 * i.RtoBefore), $"{i.RtoBefore} earlier parcel(s) came back (RTO)",
                $"पहले {i.RtoBefore} पार्सल वापस आए (RTO)");
        if (i.CancelledBefore > 0)
            Add("cancel", Math.Min(30, 15 * i.CancelledBefore), $"{i.CancelledBefore} earlier order(s) cancelled or refused",
                $"पहले {i.CancelledBefore} ऑर्डर रद्द या मना किए");

        // ---- many orders from the same phone in a short time
        if (i.SamePhoneLast24h >= 4)
            Add("burst", 30, $"{i.SamePhoneLast24h} more orders from this number in 24 hours", $"24 घंटे में इसी नंबर से {i.SamePhoneLast24h} और ऑर्डर");
        else if (i.SamePhoneLast24h >= 2)
            Add("burst", 20, $"{i.SamePhoneLast24h} more orders from this number in 24 hours", $"24 घंटे में इसी नंबर से {i.SamePhoneLast24h} और ऑर्डर");

        // ---- pincode
        if (i.PincodeServiceable == false)
            Add("pin_service", 25, "Delivery or COD is not offered to this pincode", "इस पिनकोड पर डिलीवरी या COD नहीं है");
        if (i.PincodeShipped >= 3 && i.PincodeRto * 100 >= 30 * i.PincodeShipped)
            Add("pin_rto", 20, $"{i.PincodeRto} of {i.PincodeShipped} parcels to this pincode came back",
                $"इस पिनकोड के {i.PincodeShipped} में से {i.PincodeRto} पार्सल वापस आए");

        // ---- order value against the shop's usual order
        if (i.ShopAverage > 0 && i.ShopOrders >= 5)
        {
            if (i.OrderTotal >= 3 * i.ShopAverage)
                Add("value", 20, "Order is over 3 times your usual order value", "ऑर्डर आपके आम ऑर्डर से 3 गुना से ज़्यादा का है");
            else if (i.OrderTotal >= 2 * i.ShopAverage)
                Add("value", 10, "Order is over 2 times your usual order value", "ऑर्डर आपके आम ऑर्डर से 2 गुना से ज़्यादा का है");
        }

        // ---- odd hours (India time)
        if (i.HourIst is >= 0 and < 5)
            Add("hour", 10, "Placed late at night", "देर रात किया गया ऑर्डर");

        // ---- many pieces of one product
        if (i.MaxQtyOneItem >= 10)
            Add("qty", 25, $"{i.MaxQtyOneItem} pieces of one product", $"एक ही सामान के {i.MaxQtyOneItem} पीस");
        else if (i.MaxQtyOneItem >= 5)
            Add("qty", 15, $"{i.MaxQtyOneItem} pieces of one product", $"एक ही सामान के {i.MaxQtyOneItem} पीस");

        // ---- address and phone quality
        foreach (var (key, pts, en, hi) in AddressIssues(i.Address1, i.Address2, i.City, i.Phone, i.ShippingPhone))
            Add(key, pts, en, hi);

        int score = Math.Max(0, r.Sum(x => x.Points));
        return new CodRiskResult(score, Level(score, mediumAt, highAt), r.OrderByDescending(x => x.Points).ToList());
    }

    static readonly string[] _landmarkWords =
    {
        "near", "opp", "opposite", "behind", "beside", "next to", "front", "landmark", "temple", "mandir", "masjid", "school",
        "hospital", "chowk", "market", "bazar", "bazaar", "gali", "lane", "road", "rd", "street", "nagar", "colony", "sector",
        "block", "phase", "floor", "flat", "house", "society", "apartment", "apt", "tower", "plot", "ward", "village", "post",
        "पास", "सामने", "पीछे", "मंदिर", "गली", "रोड", "नगर", "कॉलोनी", "मार्केट", "चौक"
    };

    /// <summary>Address and phone problems, each with points and plain words.</summary>
    public static IEnumerable<(string Key, int Points, string En, string Hi)> AddressIssues(string address1, string address2, string city, string phone, string shippingPhone = null)
    {
        string a = $"{address1} {address2}".Trim();
        string lower = a.ToLowerInvariant();
        int letters = a.Count(char.IsLetterOrDigit);
        if (letters < 12)
            yield return ("addr_short", 15, "Address is very short", "पता बहुत छोटा है");
        else if (!a.Any(char.IsDigit) && !_landmarkWords.Any(w => lower.Contains(w)))
            yield return ("addr_landmark", 10, "No house number or landmark in the address", "पते में मकान नंबर या लैंडमार्क नहीं");
        if (a.Length > 0 && IsJunk(a))
            yield return ("addr_junk", 20, "Address looks like random letters", "पता बेमतलब अक्षरों जैसा लगता है");

        var p = Phone10(phone);
        if (p != null && LooksFake(p))
            yield return ("phone_fake", 20, "Phone number looks made up", "फ़ोन नंबर नकली जैसा लगता है");
        var sp = Phone10(shippingPhone);
        if (p != null && sp != null && p != sp)
            yield return ("phone_mismatch", 10, "Delivery phone is different from the buyer's phone", "डिलीवरी फ़ोन ग्राहक के फ़ोन से अलग है");
    }

    /// <summary>Last 10 digits of an Indian mobile, or null.</summary>
    public static string Phone10(string raw)
    {
        var d = new string((raw ?? "").Where(char.IsDigit).ToArray());
        if (d.Length == 12 && d.StartsWith("91")) d = d[2..];
        else if (d.Length == 11 && d.StartsWith('0')) d = d[1..];
        return d.Length == 10 ? d : null;
    }

    /// <summary>9999999999, 9876543210, 9000000000 style numbers.</summary>
    public static bool LooksFake(string p10)
    {
        if (p10 == null || p10.Length != 10) return false;
        if (p10[0] < '6') return true;
        if (p10.Distinct().Count() <= 2) return true;
        if ("0123456789".Contains(p10[1..]) || "9876543210".Contains(p10)) return true;
        int run = 1, best = 1;
        for (int k = 1; k < p10.Length; k++) { run = p10[k] == p10[k - 1] ? run + 1 : 1; best = Math.Max(best, run); }
        return best >= 7;
    }

    /// <summary>"asdf asdf", "xxxxx", keyboard mashing: few distinct letters or no vowels at all in a long word.</summary>
    public static bool IsJunk(string a)
    {
        var letters = a.Where(char.IsLetter).Select(char.ToLowerInvariant).ToList();
        if (letters.Count < 5) return false;
        if (letters.All(c => c < 128))
        {
            if (letters.Distinct().Count() <= 3) return true;
            if (!letters.Any(c => "aeiouy".Contains(c))) return true;
            var low = a.ToLowerInvariant();
            if (low.Contains("asdf") || low.Contains("qwer") || low.Contains("zxcv") || low.Contains("test test")) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ actions

    public const string ActNone = "none", ActConfirm = "confirm", ActPrepaid = "prepaid", ActAdvance = "advance", ActBlock = "block";

    public static string Action(string level, string mediumAction, string highAction) => level switch
    {
        High => Norm(highAction, ActPrepaid),
        Medium => mediumAction == ActNone ? ActNone : ActConfirm,
        _ => ActNone
    };

    static string Norm(string a, string dflt) => a is ActConfirm or ActPrepaid or ActAdvance or ActBlock ? a : dflt;

    /// <summary>The prepaid saving: percent of the total, capped, whole rupees. 0 = no offer.</summary>
    public static decimal PrepaidDiscount(decimal total, decimal percent, decimal max)
    {
        if (total <= 0 || percent <= 0) return 0;
        var d = Math.Floor(total * Math.Min(percent, 50) / 100m);
        if (max > 0) d = Math.Min(d, max);
        return Math.Max(0, Math.Min(d, total - 1));
    }

    /// <summary>The advance: a fixed amount, never more than half the order, whole rupees.</summary>
    public static decimal Advance(decimal total, decimal amount)
    {
        if (total <= 0 || amount <= 0) return 0;
        return Math.Max(1, Math.Floor(Math.Min(amount, total / 2)));
    }

    // ------------------------------------------------------------------ storage

    public static string ReasonsJson(IEnumerable<CodReason> reasons)
        => JsonSerializer.Serialize(reasons.Select(x => new[] { x.Key, x.Points.ToString(System.Globalization.CultureInfo.InvariantCulture), x.En, x.Hi }));

    public static List<CodReason> ReasonsFromJson(string json)
    {
        var list = new List<CodReason>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            foreach (var a in JsonSerializer.Deserialize<string[][]>(json) ?? Array.Empty<string[]>())
                if (a.Length >= 4) list.Add(new CodReason(a[0], int.TryParse(a[1], out var p) ? p : 0, a[2], a[3]));
        }
        catch (JsonException) { }
        return list;
    }
}

public sealed record CodReason(string Key, int Points, string En, string Hi);

public sealed record CodRiskResult(int Score, string Level, List<CodReason> Reasons);

public class CodRiskInput
{
    public decimal OrderTotal { get; set; }
    public string Phone { get; set; }
    public string ShippingPhone { get; set; }
    public string Address1 { get; set; }
    public string Address2 { get; set; }
    public string City { get; set; }
    public string Pincode { get; set; }
    /// <summary>null = unknown (not checked).</summary>
    public bool? PincodeServiceable { get; set; }
    public int PincodeShipped { get; set; }
    public int PincodeRto { get; set; }
    public int OrdersBefore { get; set; }
    public int DeliveredBefore { get; set; }
    public int RtoBefore { get; set; }
    public int CancelledBefore { get; set; }
    public int SamePhoneLast24h { get; set; }
    public decimal ShopAverage { get; set; }
    public int ShopOrders { get; set; }
    public int HourIst { get; set; } = 12;
    public int MaxQtyOneItem { get; set; }
}
