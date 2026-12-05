using Smartstore.Core.Configuration;

namespace Chitrio.Easy.Settings;

public class EasySettings : ISettings
{
    /// <summary>Products with tracked stock at or below this number show as "low stock".</summary>
    public int LowStockThreshold { get; set; } = 5;

    /// <summary>
    /// Secret for GET /easy/summary.json (daily 9 pm summary pulled by Chitrio). Empty = endpoint off.
    /// Generated at install; rotate by clearing it and saving a new random value.
    /// </summary>
    public string SummaryToken { get; set; }

    /// <summary>Owner's WhatsApp number for the daily summary (10 digits or with 91). Edited on My shop.</summary>
    public string OwnerWhatsApp { get; set; }

    /// <summary>Send the daily summary (read by Chitrio; the store itself never sends).</summary>
    public bool DailySummaryEnabled { get; set; } = true;

    /// <summary>Hide a product from buyers when its counted stock reaches 0, show it again when stock comes back.</summary>
    public bool AutoHideOutOfStock { get; set; }
}
