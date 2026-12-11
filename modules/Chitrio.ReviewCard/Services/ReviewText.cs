using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Chitrio.ReviewCard.Services;

/// <summary>
/// Default card and message wording plus the honesty check for the owner's own wording.
/// Google's rules: no fake reviews, no asking only happy customers ("review gating"), no reward / discount / gift for a review.
/// Pure code (no Smartstore types) so it is unit-tested on its own.
/// </summary>
public static class ReviewText
{
    public const string HindiLineRoman = "Aapko hamari seva kaisi lagi? Review dein";
    public const string HindiLineDevanagari = "आपको हमारी सेवा कैसी लगी? Google पर रिव्यू दें";
    public const string EnglishLine = "How was our service? Please review us on Google";
    public const int MaxLine = 90;
    public const int MaxShopName = 60;

    // Wording that offers something for a review, or asks only happy customers / only good ratings.
    // Matched on lower-case text with word boundaries where a short word could hide in a longer one.
    private static readonly (Regex Rx, string Word)[] Banned = new[]
    {
        @"\bdiscount", @"\bcoupon", @"\bcash\s?back", @"\bfree\b", @"\bgift", @"\breward", @"\bprize", @"\boffer",
        @"\blucky\s?draw", @"%\s?off\b", @"\b\d+\s?%", @"\b(5|five)\s?-?\s?star", @"\bonly\s+if\b", @"\bif\s+you\s+(are|were)\s+happy",
        @"\bhappy\s+customers?\s+only", @"\bgood\s+review", @"\bpositive\s+review", @"\binaa?m\b", @"\bmuft\b", @"\bmufat\b",
        @"\bchh?oo?t\b", @"\bchh?u+t\b", @"\bmu(f|ph)a?t\b", @"\btohfa", @"\bbonus", @"\bupa?haa?r\b",
        @"\bkhush\s+(hain|hai|ho|hon)\s+to\b", @"\bsirf\s+khush", @"\bagar\s+pasand", @"\bpasand\s+aa?(ye|e|ya)\s+to\b",
        @"\bac+h*a\s+laga\s+to\b", @"\d+\s*(rs\.?|rupa?ye?|rupees?|₹)?\s*off\b", @"(\brs\.?|₹)\s*\d+", "⭐",
        "इनाम", "ईनाम", "मुफ्त", "मुफत", "छूट", "उपहार", "तोहफा", "बोनस", "कैशबैक", "ऑफर", "डिस्काउंट", "कूपन", "गिफ्ट", "फ्री",
        "लकी ड्रॉ", "5 स्टार", "पांच स्टार", "अगर पसंद", "पसंद आए तो", "पसंद आये तो", "खुश हैं तो", "खुश हो तो", "सिर्फ खुश"
    }.Select(p => (new Regex(Fold(p), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), p)).ToArray();

    /// <summary>
    /// Folds spelling variants before matching: nukta dropped (फ़ = फ), chandrabindu = anusvara (पाँच = पांच),
    /// Devanagari digits = ASCII digits. Applied to the patterns and to the owner's text alike.
    /// </summary>
    private static string Fold(string s)
    {
        var d = s.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (c == '\u093C') continue;                                   // nukta
            if (c == '\u0901') { sb.Append('\u0902'); continue; }         // chandrabindu -> anusvara
            if (c >= '\u0966' && c <= '\u096F') { sb.Append((char)('0' + (c - '\u0966'))); continue; } // ० - ९
            sb.Append(c);
        }
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    /// <summary>Returns the problem words found in the text (empty = OK).</summary>
    public static IReadOnlyList<string> FindPolicyProblems(string text)
    {
        var found = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return found;
        var t = Regex.Replace(Fold(text).ToLowerInvariant(), @"\bfeel\s+free\b", " ");
        foreach (var (rx, _) in Banned)
        {
            var m = rx.Match(t);
            if (m.Success) found.Add(m.Value.Trim());
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Trim, collapse spaces, drop control characters, cut to max length.</summary>
    public static string Clean(string s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = new string(s.Where(c => !char.IsControl(c)).ToArray());
        t = Regex.Replace(t, @"\s+", " ").Trim();
        if (t.Length > max) t = t.Substring(0, max).Trim();
        return t.Length == 0 ? null : t;
    }

    /// <summary>WhatsApp message in Hindi (Roman letters, reads on every phone keyboard).</summary>
    public static string WhatsAppHindi(string shop, string url)
        => $"Namaste! {Shop(shop)} se khareedari ke liye dhanyavaad. Aapko hamari seva kaisi lagi? " +
           $"Apna sachcha anubhav Google par likhiye, achha ho ya kharab, isse doosre grahakon ko madad milti hai:\n{url}";

    /// <summary>WhatsApp message in Hindi (Devanagari).</summary>
    public static string WhatsAppHindiDevanagari(string shop, string url)
        => $"नमस्ते! {Shop(shop)} से ख़रीदारी के लिए धन्यवाद। आपको हमारी सेवा कैसी लगी? " +
           $"अपना सच्चा अनुभव Google पर लिखिए, अच्छा हो या ख़राब, इससे दूसरे ग्राहकों को मदद मिलती है:\n{url}";

    /// <summary>WhatsApp message in English.</summary>
    public static string WhatsAppEnglish(string shop, string url)
        => $"Hello! Thank you for shopping at {Shop(shop)}. How was our service? " +
           $"Please share your honest experience on Google, good or bad. It helps other customers:\n{url}";

    private static string Shop(string shop) => string.IsNullOrWhiteSpace(shop) ? "our shop" : shop.Trim();
}
