using Smartstore.Core.Configuration;

namespace Chitrio.Easy.Settings;

/// <summary>
/// Whole-cart cap per booking: at most <see cref="MaxQuantity"/> pieces in ONE cart / order, counted over the listed
/// products (empty = every product). Off by default; per store (Setting keys "EasyCartCapSettings.*" with the store id).
/// Checked on add to cart, cart quantity update, cart page and checkout; admin order edits are not limited.
/// </summary>
public class EasyCartCapSettings : ISettings
{
    public bool Enabled { get; set; }

    /// <summary>Most pieces in one booking (0 = no cap).</summary>
    public int MaxQuantity { get; set; }

    /// <summary>Product ids counted, comma separated. Empty = all products.</summary>
    public string ProductIds { get; set; }

    /// <summary>Message in Hindi. {0} = cap, {1} = pieces the cart would hold. Empty = built-in text.</summary>
    public string MessageHi { get; set; }

    /// <summary>Message in English. Same placeholders. Empty = built-in text.</summary>
    public string MessageEn { get; set; }
}
