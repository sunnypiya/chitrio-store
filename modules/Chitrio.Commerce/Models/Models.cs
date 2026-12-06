using Smartstore.Web.Modelling;

namespace Chitrio.Commerce.Models;

public class UpiPayModel
{
    public string OrderGuid { get; set; }
    public int OrderId { get; set; }
    public string OrderNumber { get; set; }
    public decimal Amount { get; set; }
    public string AmountText { get; set; }
    public string UpiId { get; set; }
    public string PayeeName { get; set; }
    public string Link { get; set; }
    public string QrSvg { get; set; }
    public bool Paid { get; set; }
    public string Utr { get; set; }
    public bool NotConfigured { get; set; }
    public bool Hindi { get; set; }
}

public class CodConfirmModel
{
    public string OrderGuid { get; set; }
    public string Token { get; set; }
    public string OrderNumber { get; set; }
    public string AmountText { get; set; }
    public string State { get; set; }
    public bool Cancelled { get; set; }
    public bool Hindi { get; set; }

    // COD shield offers (empty when the shield is off or the order is low risk)
    /// <summary>none | confirm | prepaid | advance</summary>
    public string ShieldAction { get; set; }
    /// <summary>yes | no | null: the answer the WhatsApp button pre-picked.</summary>
    public string Pick { get; set; }
    public string PrepaidOffText { get; set; }
    public string PrepaidTotalText { get; set; }
    public string AdvanceText { get; set; }
    public string CollectText { get; set; }
    public string PayUrl { get; set; }
    public string DueText { get; set; }
    public bool AdvanceSent { get; set; }
}

public class CodAdvanceModel
{
    public string OrderGuid { get; set; }
    public string Token { get; set; }
    public string OrderNumber { get; set; }
    public string AdvanceText { get; set; }
    public string CollectText { get; set; }
    public string UpiId { get; set; }
    public string PayeeName { get; set; }
    public string Link { get; set; }
    public string QrSvg { get; set; }
    public bool Sent { get; set; }
    public bool Hindi { get; set; }
}

public class PincodeWidgetModel
{
    public string Place { get; set; }
    public decimal WeightKg { get; set; }
    public decimal Subtotal { get; set; }
    public string SavedPin { get; set; }
}

public class OrderExtrasModel
{
    public string OrderGuid { get; set; }
    public string OrderNumber { get; set; }
    public bool Hindi { get; set; }
    public bool ShowInvoice { get; set; }
    public string InvoiceTitle { get; set; }
    public bool UpiPending { get; set; }
    public bool CodAwaiting { get; set; }
    public string CodConfirmUrl { get; set; }
    /// <summary>COD shield offer on a risky order: prepaid | advance | null.</summary>
    public string CodOffer { get; set; }
    public string CodOfferAmount { get; set; }
    public string TrackingUrl { get; set; }
    public string CourierStatus { get; set; }
    public bool OnCompletedPage { get; set; }
}

public class AdminOrderPanelModel
{
    // Country gate (true for India shops)
    public bool India { get; set; } = true;
    public bool ShowGst { get; set; } = true;
    public bool ShowCourier { get; set; } = true;
    public bool ShowUpi { get; set; } = true;
    public int OrderId { get; set; }
    public string PaymentMethod { get; set; }
    public bool IsCod { get; set; }
    public bool IsUpi { get; set; }
    public bool IsPaid { get; set; }
    public string CodState { get; set; }
    public string CodConfirmUrl { get; set; }
    public string BuyerPhone { get; set; }
    public string UpiUtr { get; set; }
    public bool UpiBuyerSaysPaid { get; set; }
    public string InvoiceNo { get; set; }
    public string InvoiceTitle { get; set; }
    public string BuyerGstin { get; set; }
    public bool CourierReady { get; set; }
    public string Awb { get; set; }
    public string CourierName { get; set; }
    public string CourierStatus { get; set; }
    public string LabelUrl { get; set; }
    public string Pickup { get; set; }
    public string Pincode { get; set; }
}

[LocalizedDisplay("Plugins.Chitrio.Commerce.")]
public class ConfigurationModel : ModelBase
{
    // country gate (all true for India shops)
    public Chitrio.Commerce.Core.PackGate Gate { get; set; } = Chitrio.Commerce.Core.PackGate.India;
    // status (read only)
    public bool RazorpayReady { get; set; }
    public bool UpiReady { get; set; }
    public bool CodActive { get; set; }
    public bool UpiActive { get; set; }
    public bool ShippingActive { get; set; }
    public bool ShiprocketReady { get; set; }
    public string WebhookUrl { get; set; }
    public string DocTypeText { get; set; }
    public List<string> PincodeErrors { get; set; } = new();

    [LocalizedDisplay("*UpiId")] public string UpiId { get; set; }
    [LocalizedDisplay("*UpiPayeeName")] public string UpiPayeeName { get; set; }
    [LocalizedDisplay("*UpiFee")] public decimal UpiFee { get; set; }

    [LocalizedDisplay("*CodRulesEnabled")] public bool CodRulesEnabled { get; set; }
    [LocalizedDisplay("*CodMaxOrderTotal")] public decimal CodMaxOrderTotal { get; set; }
    [LocalizedDisplay("*CodMinOrderTotal")] public decimal CodMinOrderTotal { get; set; }
    [LocalizedDisplay("*CodFee")] public decimal CodFee { get; set; }
    [LocalizedDisplay("*CodConfirmRequired")] public bool CodConfirmRequired { get; set; }
    /// <summary>Display only (not CodShieldEnabled, so the admin save never maps it back and switches the shield off).</summary>
    public bool CodShieldIsOn { get; set; }

    [LocalizedDisplay("*OriginPincode")] public string OriginPincode { get; set; }
    [LocalizedDisplay("*PincodeBoxOnProduct")] public bool PincodeBoxOnProduct { get; set; }
    [LocalizedDisplay("*PincodeBoxOnCart")] public bool PincodeBoxOnCart { get; set; }
    [LocalizedDisplay("*SelfDeliveryPincodes")] public string SelfDeliveryPincodes { get; set; }
    [LocalizedDisplay("*SelfDeliveryFee")] public decimal SelfDeliveryFee { get; set; }
    [LocalizedDisplay("*SelfDeliveryDays")] public int SelfDeliveryDays { get; set; }
    [LocalizedDisplay("*SelfDeliveryCod")] public bool SelfDeliveryCod { get; set; }
    [LocalizedDisplay("*DeliverAllIndia")] public bool DeliverAllIndia { get; set; }
    [LocalizedDisplay("*AllIndiaFee")] public decimal AllIndiaFee { get; set; }
    [LocalizedDisplay("*AllIndiaDaysMin")] public int AllIndiaDaysMin { get; set; }
    [LocalizedDisplay("*AllIndiaDaysMax")] public int AllIndiaDaysMax { get; set; }
    [LocalizedDisplay("*AllIndiaCod")] public bool AllIndiaCod { get; set; }
    [LocalizedDisplay("*HandlingDays")] public int HandlingDays { get; set; }
    [LocalizedDisplay("*FreeDeliveryAbove")] public decimal FreeDeliveryAbove { get; set; }
    [LocalizedDisplay("*AllowPickup")] public bool AllowPickup { get; set; }

    [LocalizedDisplay("*ShiprocketEmail")] public string ShiprocketEmail { get; set; }
    [LocalizedDisplay("*ShiprocketPassword")] public string ShiprocketPassword { get; set; }
    [LocalizedDisplay("*ShiprocketPickupLocation")] public string ShiprocketPickupLocation { get; set; }
    [LocalizedDisplay("*ShiprocketLiveRates")] public bool ShiprocketLiveRates { get; set; }
    [LocalizedDisplay("*DefaultWeightKg")] public decimal DefaultWeightKg { get; set; }
    [LocalizedDisplay("*ShiprocketWebhookToken")] public string ShiprocketWebhookToken { get; set; }

    [LocalizedDisplay("*GstRegistered")] public bool GstRegistered { get; set; }
    [LocalizedDisplay("*GstComposition")] public bool GstComposition { get; set; }
    [LocalizedDisplay("*Gstin")] public string Gstin { get; set; }
    [LocalizedDisplay("*LegalName")] public string LegalName { get; set; }
    [LocalizedDisplay("*InvoiceAddress")] public string InvoiceAddress { get; set; }
    [LocalizedDisplay("*InvoiceStateAbbr")] public string InvoiceStateAbbr { get; set; }
    [LocalizedDisplay("*InvoicePrefix")] public string InvoicePrefix { get; set; }
    [LocalizedDisplay("*BillOfSupplyPrefix")] public string BillOfSupplyPrefix { get; set; }
    [LocalizedDisplay("*DefaultHsn")] public string DefaultHsn { get; set; }
    [LocalizedDisplay("*HsnByCategory")] public string HsnByCategory { get; set; }
    [LocalizedDisplay("*ShippingSac")] public string ShippingSac { get; set; }
    [LocalizedDisplay("*FssaiNumber")] public string FssaiNumber { get; set; }
    [LocalizedDisplay("*InvoiceFooter")] public string InvoiceFooter { get; set; }
    [LocalizedDisplay("*BuyerCanDownloadInvoice")] public bool BuyerCanDownloadInvoice { get; set; }
}
