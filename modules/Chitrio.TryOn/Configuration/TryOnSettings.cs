using Smartstore.Core.Configuration;

namespace Chitrio.TryOn.Settings;

/// <summary>Per-store settings. Everything is OFF until the shop owner switches it on.</summary>
public class TryOnSettings : ISettings
{
    /// <summary>Master switch for both shopper buttons.</summary>
    public bool Enabled { get; set; }
    public bool TryOnEnabled { get; set; } = true;
    public bool RoomEnabled { get; set; } = true;

    /// <summary>Blank = use the API URL and key saved in the Chitrio AI module (same Chitrio account).</summary>
    public string ApiBaseUrl { get; set; }
    public string ApiKey { get; set; }

    /// <summary>Category ids (comma list) whose products get "Mujh par try karein" / "Apni jagah mein dekhein". Blank = by words.</summary>
    public string TryOnCategoryIds { get; set; }
    public string RoomCategoryIds { get; set; }

    /// <summary>Per shopper network (IP) per day, checked in the store before anything is sent (Chitrio has its own caps too).</summary>
    public int MaxPerIpPerDay { get; set; } = 6;

    /// <summary>Signs the short-lived page tokens. Generated on first use; never shown.</summary>
    public string TokenSecret { get; set; }
}
