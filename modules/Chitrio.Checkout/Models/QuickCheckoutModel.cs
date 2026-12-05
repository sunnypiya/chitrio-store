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

    public string L(string en, string hi) => Hi ? hi : en;
    public string Err(string field) => FieldErrors.TryGetValue(field, out var e) ? e : null;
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
