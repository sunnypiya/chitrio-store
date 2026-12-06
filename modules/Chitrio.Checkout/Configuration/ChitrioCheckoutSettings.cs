using Smartstore.Core.Configuration;

namespace Chitrio.Checkout.Settings;

public class ChitrioCheckoutSettings : ISettings
{
    /// <summary>Replace the 5-step checkout with the one-page India checkout (/checkout/fast).</summary>
    public bool OnePageEnabled { get; set; } = true;

    /// <summary>Fill city and state from the pincode (India Post lookup, cached; falls back to a built-in pincode-to-state table).</summary>
    public bool PincodeLookupEnabled { get; set; } = true;

    /// <summary>Show "Order on WhatsApp" on the product page, cart and checkout (needs ChitrioStoreSettings.WhatsAppNumber).</summary>
    public bool OrderOnWhatsAppEnabled { get; set; } = true;

    /// <summary>Share button (phone share sheet, WhatsApp fallback) on the product page.</summary>
    public bool ShareButtonEnabled { get; set; } = true;

    /// <summary>Preload the main product picture so it paints first.</summary>
    public bool PreloadMainImage { get; set; } = true;

    /// <summary>Trust line in the checkout and footer: shop phone, GSTIN and FSSAI licence number.</summary>
    public string ShopPhone { get; set; }
    public string FssaiNumber { get; set; }

    /// <summary>Serve resized JPEG/PNG pictures as WebP when the browser accepts it.</summary>
    public bool WebPThumbnails { get; set; } = true;

    /// <summary>
    /// Shops outside India: take card (Stripe) and PayPal payments on the one-page checkout itself.
    /// Off = our page collects address, delivery and the payment choice, then the gateway's own payment and confirm steps finish the order.
    /// </summary>
    public bool InlineGatewayPayments { get; set; } = true;

    /// <summary>Hide the vendor news card on the admin dashboard and stop it calling home.</summary>
    public bool HideAdminNewsFeed { get; set; } = true;
}
