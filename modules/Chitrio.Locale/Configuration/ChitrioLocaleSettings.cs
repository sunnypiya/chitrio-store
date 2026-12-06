namespace Chitrio.Locale.Configuration;

/// <summary>
/// Keys other Chitrio modules read (contract): ChitrioLocaleSettings.CountryCode and ChitrioLocaleSettings.PackJson, StoreId 0.
/// Missing or empty CountryCode = IN. Nothing here is written for an India shop.
/// </summary>
public class ChitrioLocaleSettings : ISettings
{
    public string CountryCode { get; set; }
    public string PackJson { get; set; }
    public int PackVersion { get; set; }
    public string AppliedOnUtc { get; set; }

    /// <summary>"flat" (default) or "weight": what the owner chose on the Shipping rates page.</summary>
    public string ShippingMode { get; set; }

    /// <summary>Where order alerts go when it is not the "from" address of the shop's email account.</summary>
    public string OwnerAlertEmail { get; set; }
}
