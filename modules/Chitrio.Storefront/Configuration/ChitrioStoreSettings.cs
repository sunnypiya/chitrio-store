using Smartstore.Core.Configuration;

namespace Chitrio.Storefront.Settings;

public class ChitrioStoreSettings : ISettings
{
    public bool PwaEnabled { get; set; } = true;
    public string AppName { get; set; }
    public string AppShortName { get; set; }
    public string ThemeColor { get; set; } = "#e3660b";
    public string BackgroundColor { get; set; } = "#ffffff";

    /// <summary>Banner text on top of every page. Empty = hidden.</summary>
    public string DemoNotice { get; set; }

    /// <summary>AGPL section 13: link where users can get the source code of this store.</summary>
    public string SourceCodeUrl { get; set; } = "https://github.com/sunnypiya/chitrio-store";

    /// <summary>Home page banner image URL (empty = none) and its link.</summary>
    public string HeroImageUrl { get; set; }
    public string HeroLink { get; set; }

    /// <summary>Optional phone-size hero image (empty = HeroImageUrl). Shown cropped to the right side.</summary>
    public string HeroMobileImageUrl { get; set; }

    /// <summary>Text drawn over the hero image (empty title = store name).</summary>
    public string HeroTitle { get; set; }
    public string HeroSubtitle { get; set; }
    public string HeroCta { get; set; }

    /// <summary>Announcement bar messages, separated by "|". Empty = COD/UPI defaults.</summary>
    public string Announcement { get; set; }

    /// <summary>Hindi versions shown when the buyer picks Hindi (empty = the English text above).</summary>
    public string DemoNoticeHi { get; set; }
    public string HeroTitleHi { get; set; }
    public string HeroSubtitleHi { get; set; }
    public string HeroCtaHi { get; set; }
    public string AnnouncementHi { get; set; }

    /// <summary>WhatsApp number for the chat button (10 digits or with 91). Empty = button hidden.</summary>
    public string WhatsAppNumber { get; set; }

    /// <summary>Shop type for trust copy: food, fashion or empty.</summary>
    public string Vertical { get; set; }

    /// <summary>One-time token for POST /chitrio/seed-demo. Cleared after use.</summary>
    public string SeedToken { get; set; }
}
