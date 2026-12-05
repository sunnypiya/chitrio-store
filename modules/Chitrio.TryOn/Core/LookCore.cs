using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Chitrio.TryOn.Core;

/// <summary>Which shopper button a product gets.</summary>
public enum LookMode { None, TryOn, Room }

/// <summary>
/// Pure store-side rules (no database, no network), unit-tested in Chitrio.TryOn.Tests:
/// which button a product shows, the signed short-lived page token, the hashed shopper keys sent to Chitrio,
/// the store-side per-IP brake, and product dimensions in centimetres. All AI work happens in the shop's Chitrio account.
/// </summary>
public static class LookCore
{
    /// <summary>Product generic attribute: "auto" (default), "tryon", "room" or "off". Set by the shop owner per product.</summary>
    public const string ProductModeKey = "Chitrio.Look";

    private static readonly string[] ClothingWords =
    {
        "kurta", "kurti", "saree", "sari", "dress", "shirt", "t-shirt", "tshirt", "tee", "top", "jeans", "trouser", "pant",
        "skirt", "lehenga", "anarkali", "salwar", "suit", "jacket", "blazer", "sherwani", "frock", "gown", "hoodie", "sweater",
        "sweatshirt", "palazzo", "nehru", "kaftan", "tunic", "blouse", "coat", "dupatta", "shrug", "cardigan", "jumpsuit",
        "co-ord", "coord", "dhoti", "pyjama", "pajama", "nightwear", "ethnic wear", "western wear", "apparel", "clothing",
    };

    private static readonly string[] RoomWords =
    {
        "chair", "armchair", "recliner", "sofa", "loveseat", "table", "bed", "almirah", "almari", "wardrobe", "cabinet", "shelf", "rack", "lamp", "painting",
        "frame", "wall art", "wall decor", "clock", "mirror", "rug", "carpet", "curtain", "plant", "planter", "pot", "vase",
        "decor", "showpiece", "idol", "statue", "furniture", "diwan", "divan", "stool", "bench", "cupboard", "tv unit",
        "jhoola", "swing", "mandir", "chandelier", "jhoomar", "bookcase", "dresser", "side table", "wall hanging", "tapestry",
        "fridge", "refrigerator", "cooler", "washing machine", "television", "air conditioner",
    };

    /// <summary>Children's clothes NEVER get try-on: we only ever edit photos of adults.</summary>
    private static readonly string[] KidsWords = { "kid", "kids", "child", "children", "baby", "infant", "toddler", "boys", "girls", "boy's", "girl's", "school uniform", "frock" };

    /// <summary>
    /// The button for one product. Owner's per-product pick first ("off" wins over everything), then the store's category
    /// lists, then words in the product name + category names. Children's wear never gets try-on.
    /// </summary>
    public static LookMode ModeFor(string productPick, IEnumerable<int> productCategoryIds, string tryOnCategoryIds, string roomCategoryIds,
        string name, IEnumerable<string> categoryNames, bool tryOnOn, bool roomOn)
    {
        string pick = (productPick ?? "").Trim().ToLowerInvariant();
        string text = " " + ((name ?? "") + " " + string.Join(" ", categoryNames ?? Array.Empty<string>())).ToLowerInvariant() + " ";
        bool kids = KidsWords.Any(w => ContainsWord(text, w));
        LookMode Gate(LookMode m) => m switch
        {
            LookMode.TryOn when tryOnOn && !kids => LookMode.TryOn,
            LookMode.Room when roomOn => LookMode.Room,
            _ => LookMode.None,
        };
        if (pick == "off") return LookMode.None;
        if (pick == "tryon") return Gate(LookMode.TryOn);
        if (pick == "room") return Gate(LookMode.Room);

        var cats = new HashSet<int>(productCategoryIds ?? Array.Empty<int>());
        if (Ids(tryOnCategoryIds).Overlaps(cats)) return Gate(LookMode.TryOn);
        if (Ids(roomCategoryIds).Overlaps(cats)) return Gate(LookMode.Room);

        if (ClothingWords.Any(w => ContainsWord(text, w))) return Gate(LookMode.TryOn);
        if (RoomWords.Any(w => ContainsWord(text, w))) return Gate(LookMode.Room);
        return LookMode.None;
    }

    /// <summary>Whole-word match (so "top" does not hit "laptop", "pot" does not hit "spot").</summary>
    public static bool ContainsWord(string text, string word)
    {
        int i = 0;
        while ((i = text.IndexOf(word, i, StringComparison.Ordinal)) >= 0)
        {
            bool left = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
            int end = i + word.Length;
            // allow a plural "s" / "es"
            if (end < text.Length && text[end] == 's') end++;
            else if (end + 1 < text.Length && text[end] == 'e' && text[end + 1] == 's') end += 2;
            bool right = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (left && right) return true;
            i++;
        }
        return false;
    }

    public static HashSet<int> Ids(string csv) => new((csv ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0).Where(v => v > 0));

    // ------------------------------------------------------------------------------------------ token --

    public static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>"productId.expiryUnix.sig": signed for ONE product, ONE visitor, a short time (default 30 min). It proves the
    /// upload came from our own product page in a real visit; it is not a login.</summary>
    public static string MintToken(string secret, int productId, Guid visitor, DateTimeOffset now, int minutes = 30)
    {
        long exp = now.AddMinutes(Math.Clamp(minutes, 1, 120)).ToUnixTimeSeconds();
        return $"{productId}.{exp}.{Sign(secret, $"v1|{productId}|{visitor:N}|{exp}")}";
    }

    /// <summary>True when the token was minted by this store for this product and this visitor, and has not expired.</summary>
    public static bool CheckToken(string secret, string token, int productId, Guid visitor, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(token)) return false;
        var parts = token.Split('.');
        if (parts.Length != 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid != productId) return false;
        if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var exp)) return false;
        if (now.ToUnixTimeSeconds() > exp || exp - now.ToUnixTimeSeconds() > 121 * 60) return false;
        var expected = Encoding.ASCII.GetBytes(Sign(secret, $"v1|{productId}|{visitor:N}|{exp}"));
        var given = Encoding.ASCII.GetBytes(parts[2]);
        return expected.Length == given.Length && CryptographicOperations.FixedTimeEquals(expected, given);
    }

    private static string Sign(string secret, string data)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(data))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>What Chitrio sees instead of a visitor id or an IP: a keyed hash (hex, 32 chars). Never reversible, and
    /// different per store because the key is the store's own secret.</summary>
    public static string Hash(string secret, string kind, string value)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret ?? ""));
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(kind + "|" + (value ?? "")))).ToLowerInvariant()[..32];
    }

    // ------------------------------------------------------------------------------------------ per-IP brake --

    private static readonly ConcurrentDictionary<string, int> _ipToday = new();
    private static string _ipDay = "";

    /// <summary>Count one look for this IP today. False = over the store's own per-IP limit (0 = no limit).</summary>
    public static bool TryTakeIp(string ipHash, int perDay, DateTime utcNow)
    {
        string day = utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (_ipDay != day) { _ipToday.Clear(); _ipDay = day; }
        if (perDay <= 0) return true;
        int n = _ipToday.AddOrUpdate(ipHash ?? "", 1, (_, v) => v + 1);
        if (n <= perDay) return true;
        _ipToday.AddOrUpdate(ipHash ?? "", 0, (_, v) => v - 1);
        return false;
    }

    // ------------------------------------------------------------------------------------------ which visitor owns a look --

    private static readonly ConcurrentDictionary<string, (Guid Visitor, DateTime Until)> _owners = new();

    /// <summary>Remember which visitor started a look, so only that visitor can see or delete the result (never the shop).</summary>
    public static void Own(string lookId, Guid visitor, DateTime utcNow)
    {
        foreach (var kv in _owners.Where(k => k.Value.Until < utcNow).ToList()) _owners.TryRemove(kv.Key, out _);
        _owners[lookId] = (visitor, utcNow.AddHours(24));
    }

    public static bool Owns(string lookId, Guid visitor, DateTime utcNow) =>
        lookId != null && _owners.TryGetValue(lookId, out var o) && o.Visitor == visitor && o.Until >= utcNow;

    public static bool ValidLookId(string id) => id != null && id.Length == 32 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    // ------------------------------------------------------------------------------------------ size --

    /// <summary>A product dimension in the store's base unit, in centimetres. Unknown unit = 0 (no size hint is better than a
    /// wrong one).</summary>
    public static double ToCm(decimal value, string unitKeyword)
    {
        if (value <= 0) return 0;
        string u = (unitKeyword ?? "").Trim().ToLowerInvariant();
        double v = (double)value;
        if (u.StartsWith("milli") || u == "mm") return v / 10;
        if (u.StartsWith("centi") || u == "cm") return v;
        if (u.StartsWith("inch") || u == "in") return v * 2.54;
        if (u.StartsWith("feet") || u.StartsWith("foot") || u == "ft") return v * 30.48;
        if (u.StartsWith("meter") || u.StartsWith("metre") || u == "m") return v * 100;
        return 0;
    }
}
