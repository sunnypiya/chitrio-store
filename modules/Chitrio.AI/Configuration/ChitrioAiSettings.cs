using Smartstore.Core.Configuration;

namespace Chitrio.AI.Settings;

/// <summary>Per-store settings. The API key comes from the shop's Chitrio account (Settings > API keys).</summary>
public class ChitrioAiSettings : ISettings
{
    public string ApiBaseUrl { get; set; } = "https://chitrio.com";
    public string ApiKey { get; set; }
    /// <summary>Video language: hi, en or hinglish.</summary>
    public string DefaultLanguage { get; set; } = "hi";
    /// <summary>Only 9:16 is made today.</summary>
    public string DefaultAspect { get; set; } = "9:16";
    public int DefaultLengthSec { get; set; } = 15;

    /// <summary>Monthly video pack: on the 1st of each month, videos for the shop's top products, without the owner asking.
    /// Off by default; each video only if its price is at most <see cref="MonthlyPackMaxCredits"/>.</summary>
    public bool MonthlyPackEnabled { get; set; }
    public int MonthlyPackCount { get; set; } = 4;
    /// <summary>The most one pack video may cost (credits, as quoted by Chitrio). 0 = only videos covered by a pass.</summary>
    public int MonthlyPackMaxCredits { get; set; }
    /// <summary>"yyyy-MM" of the last pack (one per calendar month).</summary>
    public string MonthlyPackLastMonth { get; set; }
    public string MonthlyPackLastResult { get; set; }
}
