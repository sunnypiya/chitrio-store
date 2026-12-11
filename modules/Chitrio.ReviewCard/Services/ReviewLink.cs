using System;
using System.Text.RegularExpressions;

namespace Chitrio.ReviewCard.Services;

/// <summary>What the owner typed, turned into the link the QR code and the WhatsApp message use.</summary>
public enum ReviewLinkKind
{
    /// <summary>Nothing usable typed yet.</summary>
    None,
    /// <summary>A Google link (review link from Google Business Profile, g.page, maps.app.goo.gl, google.com/maps ...).</summary>
    GoogleLink,
    /// <summary>A Google Place ID: opens the "write a review" box directly (best).</summary>
    PlaceId,
    /// <summary>Only a shop name: opens a Google Maps search; the customer taps the shop, then "Write a review".</summary>
    PlaceSearch
}

public sealed class ReviewLinkResult
{
    public ReviewLinkKind Kind { get; init; }
    public string Url { get; init; }
    /// <summary>English problem text when the input cannot be used (Kind = None and input not empty).</summary>
    public string Error { get; init; }
    /// <summary>Hindi problem text.</summary>
    public string ErrorHi { get; init; }

    public bool Ok => Kind != ReviewLinkKind.None && Url != null;
    /// <summary>True when the QR opens the review box (or the shop's own Google page) in one tap.</summary>
    public bool OneTap => Kind is ReviewLinkKind.GoogleLink or ReviewLinkKind.PlaceId;
}

/// <summary>
/// Accepts a Google review link, a Google Maps / Business Profile link, a Google Place ID or a shop name.
/// Pure code (no Smartstore types) so it is unit-tested on its own. Never throws.
/// </summary>
public static class ReviewLink
{
    public const int MaxInput = 500;

    // google.com, google.co.in, google.com.au, maps.google.com, search.google.com, business.google.com ...
    private static readonly Regex GoogleHost = new(@"(^|\.)google\.(com|co\.[a-z]{2}|com\.[a-z]{2}|[a-z]{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PlaceIdRx = new(@"^(ChIJ|GhIJ|EiI|Ei[A-Za-z0-9])[A-Za-z0-9_\-]{10,300}$", RegexOptions.CultureInvariant);
    private static readonly Regex SchemeLess = new(@"^(g\.page|maps\.app\.goo\.gl|goo\.gl/maps|(www\.|maps\.|search\.|business\.)?google\.[a-z.]{2,7})/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ReviewLinkResult Resolve(string input)
    {
        try
        {
            var s = (input ?? string.Empty).Trim();
            if (s.Length == 0) return new ReviewLinkResult { Kind = ReviewLinkKind.None };
            if (s.Length > MaxInput)
            {
                return Fail("This is too long. Paste only the review link (it starts with https://).",
                    "यह बहुत लंबा है। सिर्फ़ रिव्यू लिंक डालें (https:// से शुरू होता है)।");
            }

            if (PlaceIdRx.IsMatch(s))
            {
                return new ReviewLinkResult { Kind = ReviewLinkKind.PlaceId, Url = "https://search.google.com/local/writereview?placeid=" + s };
            }

            if (SchemeLess.IsMatch(s)) s = "https://" + s;

            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(s, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                {
                    return Fail("This link is not complete. Copy it again from Google.", "यह लिंक अधूरा है। Google से दोबारा कॉपी करें।");
                }

                if (!IsGoogle(uri))
                {
                    return Fail("Please use a Google link (Google Maps or your Google Business Profile). Other sites are not allowed here.",
                        "कृपया Google का लिंक डालें (Google Maps या आपकी Google Business Profile)। दूसरी साइट का लिंक यहाँ नहीं चलेगा।");
                }

                var b = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 };
                return new ReviewLinkResult { Kind = ReviewLinkKind.GoogleLink, Url = b.Uri.AbsoluteUri };
            }

            if (s.Contains("://") || s.Contains('<') || s.Contains('>'))
            {
                return Fail("Please use a Google link that starts with https://", "कृपया https:// से शुरू होने वाला Google लिंक डालें।");
            }

            if (s.Length < 3 || s.Length > 150)
            {
                return Fail("Type your shop name with area and city, for example: Sharma Sweets, Lajpat Nagar, Delhi.",
                    "दुकान का नाम, इलाका और शहर लिखें, जैसे: Sharma Sweets, Lajpat Nagar, Delhi.");
            }

            return new ReviewLinkResult
            {
                Kind = ReviewLinkKind.PlaceSearch,
                Url = "https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(s)
            };
        }
        catch
        {
            return Fail("This link could not be read. Copy it again from Google.", "यह लिंक पढ़ा नहीं जा सका। Google से दोबारा कॉपी करें।");
        }
    }

    public static bool IsGoogle(Uri uri)
    {
        var h = uri.Host.ToLowerInvariant();
        if (h == "g.page" || h.EndsWith(".g.page", StringComparison.Ordinal)) return true;
        if (h == "maps.app.goo.gl") return true;
        if (h == "goo.gl" && uri.AbsolutePath.StartsWith("/maps", StringComparison.OrdinalIgnoreCase)) return true;
        return GoogleHost.IsMatch(h);
    }

    private static ReviewLinkResult Fail(string en, string hi) => new() { Kind = ReviewLinkKind.None, Error = en, ErrorHi = hi };
}
