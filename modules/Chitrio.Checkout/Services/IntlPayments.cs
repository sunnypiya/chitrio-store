using System;

namespace Chitrio.Checkout.Services;

/// <summary>
/// Which payment methods the one-page checkout offers in a shop outside India.
/// The shop's own Stripe and PayPal accounts (Smartstore's bundled modules) take the money; nothing passes through us.
/// Pure rules, no Smartstore types.
/// </summary>
public static class IntlPayments
{
    public const string Stripe = "Payments.StripeElements";
    public const string PayPal = "Payments.PayPalStandard";
    public const string Cod = "Payments.CashOnDelivery";
    const string PayPalFamily = "Payments.PayPal";

    public static bool IsStripe(string systemName) => string.Equals(systemName, Stripe, StringComparison.OrdinalIgnoreCase);
    public static bool IsPayPal(string systemName) => string.Equals(systemName, PayPal, StringComparison.OrdinalIgnoreCase);
    public static bool IsPayPalFamily(string systemName) => systemName != null && systemName.StartsWith(PayPalFamily, StringComparison.OrdinalIgnoreCase);

    /// <summary>A method that needs the gateway's script and keys (as opposed to pay on pickup, bank transfer, cash on delivery).</summary>
    public static bool IsGateway(string systemName) => IsStripe(systemName) || IsPayPalFamily(systemName);

    /// <summary>
    /// Is this active payment method shown to the buyer?
    /// A gateway whose keys the shop has not entered yet is never offered. Of the PayPal family only the PayPal button is
    /// wired into the one-page checkout. Cash on delivery follows the country pack.
    /// </summary>
    public static bool IsOffered(string systemName, bool stripeKeysSet, bool payPalKeysSet, bool codAllowed)
    {
        if (string.IsNullOrWhiteSpace(systemName)) return false;
        if (IsStripe(systemName)) return stripeKeysSet;
        if (IsPayPalFamily(systemName)) return IsPayPal(systemName) && payPalKeysSet;
        if (string.Equals(systemName, Cod, StringComparison.OrdinalIgnoreCase)) return codAllowed;
        return true;
    }
}
