using Smartstore.Web.Modelling;

namespace Chitrio.WhatsApp.Models;

[LocalizedDisplay("Plugins.Chitrio.WhatsApp.")]
public class ConfigurationModel : ModelBase
{
    [LocalizedDisplay("*Enabled")] public bool Enabled { get; set; }
    [LocalizedDisplay("*OwnerPhone")] public string OwnerPhone { get; set; }
    [LocalizedDisplay("*OwnerAlerts")] public bool OwnerAlerts { get; set; }
    [LocalizedDisplay("*OwnerLanguage")] public string OwnerLanguage { get; set; }
    [LocalizedDisplay("*BuyerUpdates")] public bool BuyerUpdates { get; set; }
    [LocalizedDisplay("*OptInPreChecked")] public bool OptInPreChecked { get; set; }
    [LocalizedDisplay("*CartReminder")] public bool CartReminder { get; set; }
    [LocalizedDisplay("*CartFirstHours")] public int CartFirstHours { get; set; }
    [LocalizedDisplay("*CartSecondHours")] public int CartSecondHours { get; set; }
    [LocalizedDisplay("*CartCoupon")] public string CartCoupon { get; set; }
    [LocalizedDisplay("*AiReplies")] public bool AiReplies { get; set; }
    [LocalizedDisplay("*ShopHours")] public string ShopHours { get; set; }
    [LocalizedDisplay("*ApiBaseUrl")] public string ApiBaseUrl { get; set; }
    /// <summary>Write-only: blank on save keeps the stored key.</summary>
    [LocalizedDisplay("*ApiKey")] public string ApiKey { get; set; }
    public string ApiKeyMasked { get; set; }
    public bool UsesAiKey { get; set; }
    /// <summary>Country gate (India: all true).</summary>
    public bool ForThisCountry { get; set; } = true;
    public bool HindiOk { get; set; } = true;
    public string Dial { get; set; } = "+91";
}
