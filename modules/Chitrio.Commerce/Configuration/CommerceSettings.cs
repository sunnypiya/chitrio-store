using Chitrio.Commerce.Core;
using Smartstore.Core.Configuration;

namespace Chitrio.Commerce.Settings;

/// <summary>
/// Per-store India money + delivery settings. Every shop uses its OWN UPI ID, GSTIN and courier account.
/// </summary>
public class CommerceSettings : ISettings
{
    // ---- UPI QR (day-one online payment, no gateway KYC needed) ----
    public string UpiId { get; set; }
    public string UpiPayeeName { get; set; }
    public decimal UpiFee { get; set; }

    // ---- COD rules (apply to the built-in Cash on Delivery method) ----
    public bool CodRulesEnabled { get; set; } = true;
    public decimal CodMaxOrderTotal { get; set; } = 5000;
    public decimal CodMinOrderTotal { get; set; }
    /// <summary>COD fee, mirrored into the built-in COD method's AdditionalFee on save.</summary>
    public decimal CodFee { get; set; }
    /// <summary>COD orders wait for the buyer (WhatsApp link) or the owner (call) to confirm before dispatch.</summary>
    public bool CodConfirmRequired { get; set; } = true;

    // ---- COD shield (risk score per COD order). OFF by default; when ON it replaces CodConfirmRequired:
    //      low = normal, medium = buyer confirms first, high = the owner's pick below.
    public bool CodShieldEnabled { get; set; }
    public int CodShieldMediumAt { get; set; } = 30;
    public int CodShieldHighAt { get; set; } = 60;
    /// <summary>confirm | none</summary>
    public string CodShieldMediumAction { get; set; } = "confirm";
    /// <summary>confirm | prepaid (offer online pay with a saving) | advance (small advance online) | block (no COD for that order)</summary>
    public string CodShieldHighAction { get; set; } = "prepaid";
    /// <summary>Hours the buyer has to confirm.</summary>
    public int CodShieldConfirmHours { get; set; } = 12;
    /// <summary>remind (remind once, then the owner decides) | cancel (cancel automatically)</summary>
    public string CodShieldNoReply { get; set; } = "remind";
    public decimal CodShieldPrepaidPercent { get; set; } = 5;
    public decimal CodShieldPrepaidMax { get; set; } = 100;
    public decimal CodShieldAdvance { get; set; } = 99;

    // ---- Delivery ----
    public string OriginPincode { get; set; }
    public bool PincodeBoxOnProduct { get; set; } = true;
    public bool PincodeBoxOnCart { get; set; } = true;
    public string SelfDeliveryPincodes { get; set; }
    public decimal SelfDeliveryFee { get; set; }
    public int SelfDeliveryDays { get; set; } = 1;
    public bool SelfDeliveryCod { get; set; } = true;
    public bool DeliverAllIndia { get; set; } = true;
    public decimal AllIndiaFee { get; set; } = 60;
    public int AllIndiaDaysMin { get; set; } = 3;
    public int AllIndiaDaysMax { get; set; } = 7;
    public bool AllIndiaCod { get; set; } = true;
    public int HandlingDays { get; set; } = 1;
    public decimal FreeDeliveryAbove { get; set; }
    public bool AllowPickup { get; set; } = true;

    // ---- Courier (Shiprocket, the shop's own account) ----
    public string ShiprocketEmail { get; set; }
    public string ShiprocketPassword { get; set; }
    public string ShiprocketPickupLocation { get; set; } = "Primary";
    /// <summary>true = buyer pays the live courier rate; false = buyer pays AllIndiaFee, courier only for booking.</summary>
    public bool ShiprocketLiveRates { get; set; } = true;
    public decimal DefaultWeightKg { get; set; } = 0.5m;
    public string ShiprocketWebhookToken { get; set; }

    // ---- GST ----
    public bool GstRegistered { get; set; }
    public bool GstComposition { get; set; }
    public string Gstin { get; set; }
    public string LegalName { get; set; }
    public string InvoiceAddress { get; set; }
    public string InvoiceStateAbbr { get; set; }
    public string InvoicePrefix { get; set; } = "INV";
    public string BillOfSupplyPrefix { get; set; } = "BOS";
    public string DefaultHsn { get; set; }
    public string HsnByCategory { get; set; }
    public string ShippingSac { get; set; } = "996812";
    public string FssaiNumber { get; set; }
    public string InvoiceFooter { get; set; }
    public bool BuyerCanDownloadInvoice { get; set; } = true;

    public DeliveryDefaults ToDefaults() => new()
    {
        SelfDeliveryPincodes = SelfDeliveryPincodes,
        SelfDeliveryFee = SelfDeliveryFee,
        SelfDeliveryDays = SelfDeliveryDays,
        SelfDeliveryCod = SelfDeliveryCod,
        DeliverAllIndia = DeliverAllIndia,
        AllIndiaFee = AllIndiaFee,
        AllIndiaDaysMin = AllIndiaDaysMin,
        AllIndiaDaysMax = AllIndiaDaysMax,
        AllIndiaCod = AllIndiaCod,
        HandlingDays = HandlingDays,
        FreeDeliveryAbove = FreeDeliveryAbove
    };

    public bool UpiReady => Upi.IsValidVpa(UpiId);
    public bool ShiprocketReady => ShiprocketApi.IsConfigured(ShiprocketEmail, ShiprocketPassword) && Pincode.IsValid(OriginPincode);
    public GstDocType DocType => GstRegistered && !GstComposition && Chitrio.Commerce.Core.Gstin.IsValid(Gstin) ? GstDocType.TaxInvoice : GstDocType.BillOfSupply;
}
