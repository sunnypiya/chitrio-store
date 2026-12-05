using Smartstore.Core.Configuration;

namespace Chitrio.Razorpay.Settings;

/// <summary>
/// Per-store Razorpay settings. Every shop uses its OWN Razorpay account.
/// </summary>
public class RazorpaySettings : ISettings
{
    public string KeyId { get; set; }
    public string KeySecret { get; set; }
    public string WebhookSecret { get; set; }

    /// <summary>true = payment is captured automatically (order marked paid). false = authorize only, admin captures later.</summary>
    public bool AutoCapture { get; set; } = true;

    /// <summary>Business name shown in the payment window. Empty = store name.</summary>
    public string BusinessName { get; set; }

    public string ThemeColor { get; set; } = "#e3660b";

    public decimal AdditionalFee { get; set; }
    public bool AdditionalFeePercentage { get; set; }
}
