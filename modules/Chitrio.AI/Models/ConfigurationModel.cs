using Smartstore.Web.Modelling;

namespace Chitrio.AI.Models;

[LocalizedDisplay("Plugins.Chitrio.AI.")]
public class ConfigurationModel : ModelBase
{
    [LocalizedDisplay("*ApiBaseUrl")] public string ApiBaseUrl { get; set; }
    /// <summary>Write-only: blank on save keeps the stored key.</summary>
    [LocalizedDisplay("*ApiKey")] public string ApiKey { get; set; }
    public string ApiKeyMasked { get; set; }
    [LocalizedDisplay("*DefaultLanguage")] public string DefaultLanguage { get; set; }
    [LocalizedDisplay("*DefaultAspect")] public string DefaultAspect { get; set; }
    [LocalizedDisplay("*DefaultLengthSec")] public int DefaultLengthSec { get; set; }
    [LocalizedDisplay("*MonthlyPackEnabled")] public bool MonthlyPackEnabled { get; set; }
    [LocalizedDisplay("*MonthlyPackCount")] public int MonthlyPackCount { get; set; }
    [LocalizedDisplay("*MonthlyPackMaxCredits")] public int MonthlyPackMaxCredits { get; set; }
    public string MonthlyPackLastMonth { get; set; }
    public string MonthlyPackLastResult { get; set; }
}
