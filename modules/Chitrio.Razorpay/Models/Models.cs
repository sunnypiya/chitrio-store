using Smartstore.Web.Modelling;

namespace Chitrio.Razorpay.Models;

[LocalizedDisplay("Plugins.Chitrio.Razorpay.")]
public class ConfigurationModel : ModelBase
{
    [LocalizedDisplay("*KeyId")] public string KeyId { get; set; }
    [LocalizedDisplay("*KeySecret")] public string KeySecret { get; set; }
    [LocalizedDisplay("*WebhookSecret")] public string WebhookSecret { get; set; }
    [LocalizedDisplay("*WebhookUrl")] public string WebhookUrl { get; set; }
    [LocalizedDisplay("*AutoCapture")] public bool AutoCapture { get; set; }
    [LocalizedDisplay("*BusinessName")] public string BusinessName { get; set; }
    [LocalizedDisplay("*ThemeColor")] public string ThemeColor { get; set; }
    [LocalizedDisplay("*AdditionalFee")] public decimal AdditionalFee { get; set; }
    [LocalizedDisplay("*AdditionalFeePercentage")] public bool AdditionalFeePercentage { get; set; }
    /// <summary>Country gate: false outside India (the gateway settles in INR only).</summary>
    public bool ForThisCountry { get; set; } = true;
    public bool IsConfigured { get; set; }
    public bool IsLive { get; set; }
    public bool HasWebhookSecret { get; set; }
}

public class PayModel
{
    public Guid OrderGuid { get; set; }
    public int OrderId { get; set; }
    public string OrderNumber { get; set; }
    public string KeyId { get; set; }
    public string RazorpayOrderId { get; set; }
    public long AmountPaise { get; set; }
    public string AmountFormatted { get; set; }
    public string BusinessName { get; set; }
    public string ThemeColor { get; set; }
    public string PrefillName { get; set; }
    public string PrefillEmail { get; set; }
    public string PrefillPhone { get; set; }
    public bool NotConfigured { get; set; }
    public string Error { get; set; }
    /// <summary>COD shield link token (buyer opened the link in another browser). Null = own browser.</summary>
    public string Token { get; set; }
    /// <summary>Null = the normal order payment.</summary>
    public string VerifyUrl { get; set; }
    public string BackUrl { get; set; }
}
