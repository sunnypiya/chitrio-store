using Smartstore.Web.Models.Cart;
using Smartstore.Web.Models.Checkout;

namespace Chitrio.Checkout.Models;

/// <summary>Posted fields of the one-page checkout.</summary>
public class QuickCheckoutForm
{
    public string Phone { get; set; }
    public string FullName { get; set; }
    public string Pincode { get; set; }
    public string Address1 { get; set; }
    public string Address2 { get; set; }
    public string City { get; set; }
    public int? StateProvinceId { get; set; }
    public string Email { get; set; }
    public string ShippingOption { get; set; }
    public string PaymentMethod { get; set; }
    /// <summary>Shops outside India: the card or PayPal payment was authorised on this page, the order can be placed.</summary>
    public bool GatewayDone { get; set; }
}

public class QuickCheckoutModel
{
    public QuickCheckoutForm Form { get; set; } = new();
    public bool Hi { get; set; }
    public bool IsGuest { get; set; }
    public string LoginUrl { get; set; }
    public string CartUrl { get; set; }
    public List<(int Id, string Name, string Code)> States { get; set; } = [];
    public ShoppingCartModel Cart { get; set; }
    public CheckoutShippingMethodModel Shipping { get; set; } = new();
    public CheckoutPaymentMethodModel Payment { get; set; } = new();
    public bool ShippingRequired { get; set; } = true;
    public bool ShowCommentBox { get; set; }
    public string Comment { get; set; }
    public Dictionary<string, string> FieldErrors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Errors { get; set; } = [];
    public string WhatsAppUrl { get; set; }
    public string TotalFormatted { get; set; }
    public int ItemCount { get; set; }
    public string TermsUrl { get; set; }
    public string RefundUrl { get; set; }
    public string TrustLine { get; set; }
    public bool PincodeLookup { get; set; }
    /// <summary>Set when the shop's COD shield took Cash on Delivery off for this order (shown under the payment options).</summary>
    public string CodNote { get; set; }

    /// <summary>Country pack of the shop. India (the default) renders the classic form; other countries render IndexIntl.</summary>
    public Chitrio.Checkout.Services.CountryPack Pack { get; set; } = Chitrio.Checkout.Services.CountryPack.India;
    public IntlCheckout Intl { get; set; }

    public string L(string en, string hi) => Hi ? hi : en;
    public string Err(string field) => FieldErrors.TryGetValue(field, out var e) ? e : null;
}

/// <summary>Extra state of the one-page checkout for shops outside India (card and PayPal payments, totals).</summary>
public class IntlCheckout
{
    /// <summary>The shop has no usable payment method yet (for example the gateway keys are not entered).</summary>
    public bool ShopNotReady { get; set; }
    /// <summary>Card and PayPal are paid on this page (true) or on the gateway's own steps after this page (false).</summary>
    public bool Inline { get; set; }
    public bool StripeOffered { get; set; }
    public string StripePublicKey { get; set; }
    public string StripeApiVersion { get; set; }
    public string StripeCaptureMethod { get; set; }
    public bool PayPalOffered { get; set; }
    public string PayPalButtonShape { get; set; }
    public string PayPalButtonColor { get; set; }
    /// <summary>Order total in the smallest currency unit (cents) and the ISO currency code, for the card form.</summary>
    public long AmountMinor { get; set; }
    public string CurrencyCode { get; set; }
    /// <summary>A payment of this checkout is already authorised (after 3-D Secure, a bank redirect or a PayPal approval): only "Place order" is left.</summary>
    public bool PaymentAuthorised { get; set; }
    /// <summary>Place the order right away when the page opens (the buyer just came back from the bank or wallet page).</summary>
    public bool AutoSubmit { get; set; }
    public bool PricesIncludeTax { get; set; }
    public string TaxNote { get; set; }
    public string UpdateUrl { get; set; }
    public string PrepareUrl { get; set; }
    public string StripeStoreMethodUrl { get; set; }
    public string StripeConfirmUrl { get; set; }
    public string StripeCompleteUrl { get; set; }
    public string PayPalCreateOrderUrl { get; set; }
    public string PayPalInitUrl { get; set; }
}

public class ProductActionsModel
{
    public bool Hi { get; set; }
    public string WhatsAppUrl { get; set; }
    public bool ShareEnabled { get; set; }
    public string ShareUrl { get; set; }
    public string ShareTitle { get; set; }
    public string ShareText { get; set; }
    public string L(string en, string hi) => Hi ? hi : en;
}
