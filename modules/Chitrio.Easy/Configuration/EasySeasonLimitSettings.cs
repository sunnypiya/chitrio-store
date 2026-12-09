using Smartstore.Core.Configuration;

namespace Chitrio.Easy.Settings;

/// <summary>
/// Season limit per buyer / Kisan ID (subsidised items): at most <see cref="MaxQuantity"/> pieces of the listed products
/// per season, counted over this buyer's orders and the orders of every customer with the same customer number
/// (Kisan ID), cancelled orders not counted, plus what is in the cart. Off by default; per store
/// (Setting keys "EasySeasonLimitSettings.*" with the store id). Only the storefront cart and checkout are checked;
/// a manager can still add items to an order in the admin (order edit), which the activity log records.
/// </summary>
public class EasySeasonLimitSettings : ISettings
{
    public bool Enabled { get; set; }

    /// <summary>Product ids in scope, comma separated, e.g. "30" or "30,31".</summary>
    public string ProductIds { get; set; }

    /// <summary>Most pieces per buyer / Kisan ID in one season (0 = no limit).</summary>
    public int MaxQuantity { get; set; }

    /// <summary>First day of the season, yyyy-MM-dd, shop time.</summary>
    public string SeasonStart { get; set; }

    /// <summary>Last day of the season (inclusive), yyyy-MM-dd, shop time.</summary>
    public string SeasonEnd { get; set; }

    /// <summary>Season name for the message, e.g. "Rabi 2026" / "रबी 2026".</summary>
    public string SeasonName { get; set; }

    /// <summary>Message in Hindi. {0} = limit, {1} = already ordered, {2} = season name. Empty = built-in text.</summary>
    public string MessageHi { get; set; }

    /// <summary>Message in English. Same placeholders. Empty = built-in text.</summary>
    public string MessageEn { get; set; }
}
