using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;

namespace Chitrio.WhatsApp.Services;

/// <summary>
/// Where an order is, in the words a buyer gets messages for: placed, shipped, delivered, cancelled. And the owner's
/// next step on the one-tap page: accept, pack, ship, deliver, done. Pure, so one rule serves the task and the page.
/// </summary>
public static class WaStage
{
    public const string Placed = "placed", Shipped = "shipped", Delivered = "delivered", Cancelled = "cancelled";

    /// <summary>Order GenericAttributes keys (shared with the Easy admin: "packed" is a step Smartstore has no status for).</summary>
    public const string GaPlacedSent = "ChitrioWa.PlacedSent";
    public const string GaStageSent = "ChitrioWa.StageSent";
    public const string GaBuyerOptIn = "ChitrioWa.BuyerOptIn";
    public const string GaPacked = "ChitrioOrder.PackedOnUtc";
    /// <summary>Customer GenericAttributes keys: the checkout opt-in (UTC "o" round-trip string) and the number typed with it.</summary>
    public const string GaCustomerOptIn = "ChitrioWa.OptInUtc";
    public const string GaCustomerPhone = "ChitrioWa.Phone";
    public const string GaCustomerCart = "ChitrioWa.CartNudge";

    public static int Rank(string stage) => stage switch { Placed => 0, Shipped => 1, Delivered => 2, Cancelled => 9, _ => -1 };

    public static string Of(OrderStatus status, ShippingStatus shipping)
    {
        if (status == OrderStatus.Cancelled) return Cancelled;
        if (shipping == ShippingStatus.Delivered) return Delivered;
        if (shipping is ShippingStatus.Shipped or ShippingStatus.PartiallyShipped) return Shipped;
        return Placed;
    }

    /// <summary>The buyer stage to report now, or null. Only forward: a stage already sent (or passed) is never repeated.</summary>
    public static string ToSend(string current, string lastSent)
    {
        int c = Rank(current), l = Rank(lastSent ?? "");
        if (c <= 0 || c <= l) return null;
        return current;
    }

    public const string StepAccept = "accept", StepPack = "pack", StepShip = "ship", StepDeliver = "deliver", StepDone = "done";

    public static string NextStep(OrderStatus status, ShippingStatus shipping, bool packed)
    {
        if (status == OrderStatus.Cancelled || shipping == ShippingStatus.Delivered || status == OrderStatus.Complete) return StepDone;
        if (shipping is ShippingStatus.Shipped or ShippingStatus.PartiallyShipped) return StepDeliver;
        if (status == OrderStatus.Pending) return StepAccept;
        if (!packed) return StepPack;
        return StepShip;
    }

    public static bool IsCod(string paymentSystemName) =>
        (paymentSystemName ?? "").Contains("CashOnDelivery", StringComparison.OrdinalIgnoreCase)
        || (paymentSystemName ?? "").Contains("Cod", StringComparison.Ordinal);

    public static string PaymentLabel(string paymentSystemName, PaymentStatus status, bool hindi)
    {
        if (status == PaymentStatus.Paid) return hindi ? "ऑनलाइन पेमेंट हो गया" : "Paid online";
        if (IsCod(paymentSystemName)) return hindi ? "कैश ऑन डिलीवरी" : "Cash on delivery";
        return hindi ? "पेमेंट बाकी" : "Payment pending";
    }

    public static string Money(decimal amount, string currencyCode)
    {
        string n = amount % 1 == 0 ? amount.ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture)
            : amount.ToString("#,##0.00", System.Globalization.CultureInfo.InvariantCulture);
        return string.Equals(currencyCode, "INR", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(currencyCode) ? "₹" + n : currencyCode + " " + n;
    }

    /// <summary>"Kaju Katli x2, Besan Laddoo x1 + 2 more", at most about <paramref name="max"/> characters.</summary>
    public static string Items(IEnumerable<(string Name, int Qty)> lines, int max = 100, bool hindi = false)
    {
        var all = lines.Where(l => !string.IsNullOrWhiteSpace(l.Name)).Select(l => l.Name.Trim() + " x" + l.Qty).ToList();
        string More(int n) => hindi ? $" + {n} और" : $" + {n} more";
        for (int take = all.Count; take >= 1; take--)
        {
            string s = string.Join(", ", all.Take(take)) + (take < all.Count ? More(all.Count - take) : "");
            if (s.Length <= max || take == 1) return s.Length <= max + 20 ? s : s[..max] + "…";
        }
        return "";
    }

    /// <summary>"hi-IN" -> "hi"; anything else -> "en".</summary>
    public static string Lang(string culture) => (culture ?? "").StartsWith("hi", StringComparison.OrdinalIgnoreCase) ? "hi" : "en";
}
