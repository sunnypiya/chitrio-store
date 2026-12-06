using Smartstore.Web.Modelling;

namespace Chitrio.TryOn.Models;

public class LookWidgetModel
{
    public int ProductId { get; set; }
    public string Mode { get; set; }
    public string Token { get; set; }
    public bool Hindi { get; set; }
    /// <summary>Country gate: true outside India (no Hinglish lines).</summary>
    public bool PlainEnglish { get; set; }
    public bool WhatsAppShare { get; set; } = true;
    public string ProductName { get; set; }
}

[LocalizedDisplay("Plugins.Chitrio.TryOn.")]
public class ConfigurationModel : ModelBase
{
    [LocalizedDisplay("*Enabled")] public bool Enabled { get; set; }
    [LocalizedDisplay("*TryOnEnabled")] public bool TryOnEnabled { get; set; }
    [LocalizedDisplay("*RoomEnabled")] public bool RoomEnabled { get; set; }
    [LocalizedDisplay("*ApiBaseUrl")] public string ApiBaseUrl { get; set; }
    /// <summary>Write-only: blank on save keeps the stored key.</summary>
    [LocalizedDisplay("*ApiKey")] public string ApiKey { get; set; }
    public string ApiKeyMasked { get; set; }
    [LocalizedDisplay("*TryOnCategoryIds")] public string TryOnCategoryIds { get; set; }
    [LocalizedDisplay("*RoomCategoryIds")] public string RoomCategoryIds { get; set; }
    [LocalizedDisplay("*MaxPerIpPerDay")] public int MaxPerIpPerDay { get; set; }
    public string StatusText { get; set; }
}
