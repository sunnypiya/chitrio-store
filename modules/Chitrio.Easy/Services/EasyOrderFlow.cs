using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;

namespace Chitrio.Easy.Services;

/// <summary>The one next step an owner takes on an order. "None" = nothing to do.</summary>
public enum EasyStep
{
    None = 0,
    Accept = 1,
    Ship = 2,
    Deliver = 3,
    Paid = 4,
    Complete = 5,
}

/// <summary>
/// Maps Smartstore's three order statuses (order, shipping, payment) to one simple line for the owner:
/// New -> Accept -> Sent -> Delivered -> Cash received -> Done. Pure functions, unit-tested.
/// </summary>
public static class EasyOrderFlow
{
    public static bool IsCod(string paymentSystemName)
        => paymentSystemName.HasValue() && paymentSystemName.Contains("CashOnDelivery", StringComparison.OrdinalIgnoreCase);

    public static EasyStep NextStep(OrderStatus os, ShippingStatus ss, PaymentStatus ps)
    {
        if (os is OrderStatus.Cancelled or OrderStatus.Complete) return EasyStep.None;
        if (os == OrderStatus.Pending) return EasyStep.Accept;
        if (ss is ShippingStatus.NotYetShipped or ShippingStatus.PartiallyShipped) return EasyStep.Ship;
        if (ss == ShippingStatus.Shipped) return EasyStep.Deliver;
        if (ps is PaymentStatus.Pending or PaymentStatus.Authorized) return EasyStep.Paid;
        if (ps is PaymentStatus.Paid or PaymentStatus.Refunded or PaymentStatus.PartiallyRefunded or PaymentStatus.Voided) return EasyStep.Complete;
        return EasyStep.None;
    }

    /// <summary>Tab an order belongs to: new, ship, way, or "" (only in All).</summary>
    public static string Tab(OrderStatus os, ShippingStatus ss, PaymentStatus ps)
        => NextStep(os, ss, ps) switch
        {
            EasyStep.Accept => "new",
            EasyStep.Ship => "ship",
            EasyStep.Deliver => "way",
            _ => ""
        };

    /// <summary>Text key of the simple status label.</summary>
    /// <summary>Generic attribute set when the owner marks the order packed (WhatsApp owner page).</summary>
    public const string PackedKey = "ChitrioOrder.PackedOnUtc";

    public static string StatusKey(OrderStatus os, ShippingStatus ss, PaymentStatus ps, bool packed = false)
    {
        if (os == OrderStatus.Cancelled) return "st_cancelled";
        if (os == OrderStatus.Complete) return "st_done";
        if (os == OrderStatus.Pending) return "st_new";
        return ss switch
        {
            ShippingStatus.NotYetShipped or ShippingStatus.PartiallyShipped => packed ? "st_packed" : "st_accepted",
            ShippingStatus.Shipped => "st_sent",
            ShippingStatus.Delivered => "st_delivered",
            _ => "st_accepted",
        };
    }

    /// <summary>CSS tone of the status pill.</summary>
    public static string StatusTone(OrderStatus os, ShippingStatus ss, PaymentStatus ps)
        => NextStep(os, ss, ps) switch
        {
            EasyStep.Accept => "new",
            EasyStep.Ship => "warn",
            EasyStep.Deliver => "info",
            EasyStep.None => os == OrderStatus.Cancelled ? "mute" : "ok",
            _ => "ok"
        };

    public static string StepKey(EasyStep s) => s switch
    {
        EasyStep.Accept => "step_accept",
        EasyStep.Ship => "step_ship",
        EasyStep.Deliver => "step_deliver",
        EasyStep.Paid => "step_paid",
        EasyStep.Complete => "step_complete",
        _ => ""
    };

    public static bool CanCancel(OrderStatus os, ShippingStatus ss)
        => os is OrderStatus.Pending or OrderStatus.Processing && ss is not (ShippingStatus.Shipped or ShippingStatus.Delivered);

    /// <summary>Indian phone for tel:/wa.me links: digits only, 91 prefix for 10-digit numbers. Empty when not usable.</summary>
    public static string WaPhone(string phone)
    {
        if (phone.IsEmpty()) return "";
        var d = new string(phone.Where(char.IsDigit).ToArray());
        if (d.Length == 11 && d[0] == '0') d = d[1..];
        if (d.Length == 10) return "91" + d;
        if (d.Length == 12 && d.StartsWith("91")) return d;
        return d.Length >= 8 ? d : "";
    }

    /// <summary>"Rs" amount in Indian grouping without paise when whole: 2,35,000 / 99.50.</summary>
    public static string Money(decimal v)
    {
        var ci = System.Globalization.CultureInfo.GetCultureInfo("en-IN");
        return "₹" + (v == Math.Round(v) ? v.ToString("#,##0", ci) : v.ToString("#,##0.00", ci));
    }

    /// <summary>India time (no DST): start of "today" in UTC.</summary>
    public static DateTime TodayStartUtc(DateTime utcNow) => TodayStartUtc(utcNow, 330);

    /// <summary>Start of the shop's local "today" in UTC for a shop <paramref name="offsetMinutes"/> ahead of UTC.</summary>
    public static DateTime TodayStartUtc(DateTime utcNow, int offsetMinutes)
    {
        var local = utcNow.AddMinutes(offsetMinutes);
        return local.Date.AddMinutes(-offsetMinutes);
    }

    public static string Ago(string lang, DateTime createdUtc, DateTime utcNow)
    {
        var m = (int)Math.Max(0, (utcNow - createdUtc).TotalMinutes);
        bool hi = EasyText.Norm(lang) == EasyText.Hindi;
        if (m < 1) return hi ? "अभी" : "just now";
        if (m < 60) return hi ? $"{m} मिनट पहले" : $"{m} min ago";
        var h = m / 60;
        if (h < 24) return hi ? $"{h} घंटे पहले" : $"{h} h ago";
        var d = h / 24;
        if (d < 7) return hi ? $"{d} दिन पहले" : $"{d} days ago";
        return createdUtc.AddMinutes(330).ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
    }
}
