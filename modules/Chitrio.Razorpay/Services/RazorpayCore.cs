using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chitrio.Razorpay.Services;

/// <summary>
/// Pure, dependency-free Razorpay logic (signatures, amounts, webhook parsing and decisions).
/// Shared with the unit test project.
/// </summary>
public static class RazorpayCore
{
    public static string HmacSha256Hex(string payload, string secret)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret ?? string.Empty));
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(payload ?? string.Empty))).ToLowerInvariant();
    }

    public static bool FixedTimeEqualsHex(string expectedHex, string actualHex)
    {
        if (string.IsNullOrEmpty(expectedHex) || string.IsNullOrEmpty(actualHex)) return false;
        var a = Encoding.ASCII.GetBytes(expectedHex.Trim().ToLowerInvariant());
        var b = Encoding.ASCII.GetBytes(actualHex.Trim().ToLowerInvariant());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>Constant-time string compare (link tokens).</summary>
    public static bool FixedEquals(string a, string b)
    {
        var x = Encoding.UTF8.GetBytes(a ?? "");
        var y = Encoding.UTF8.GetBytes(b ?? "");
        return x.Length == y.Length && CryptographicOperations.FixedTimeEquals(x, y);
    }

    /// <summary>Checkout handler signature: HMAC_SHA256(order_id + "|" + payment_id, key_secret).</summary>
    public static bool VerifyPaymentSignature(string razorpayOrderId, string razorpayPaymentId, string signature, string keySecret)
    {
        if (string.IsNullOrWhiteSpace(razorpayOrderId) || string.IsNullOrWhiteSpace(razorpayPaymentId) || string.IsNullOrWhiteSpace(keySecret))
            return false;
        return FixedTimeEqualsHex(HmacSha256Hex(razorpayOrderId + "|" + razorpayPaymentId, keySecret), signature);
    }

    /// <summary>Webhook signature: X-Razorpay-Signature = HMAC_SHA256(raw request body, webhook_secret).</summary>
    public static bool VerifyWebhookSignature(string rawBody, string signatureHeader, string webhookSecret)
    {
        if (string.IsNullOrEmpty(rawBody) || string.IsNullOrWhiteSpace(webhookSecret)) return false;
        return FixedTimeEqualsHex(HmacSha256Hex(rawBody, webhookSecret), signatureHeader);
    }

    /// <summary>Rupees to paise (INR smallest unit), rounded half away from zero.</summary>
    public static long ToPaise(decimal amount)
        => (long)Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);

    public static decimal FromPaise(long paise) => paise / 100m;

    public static RazorpayEvent ParseWebhook(string rawBody)
    {
        using var doc = JsonDocument.Parse(rawBody);
        var root = doc.RootElement;
        var e = new RazorpayEvent { Event = Str(root, "event") };

        if (root.TryGetProperty("payload", out var payload))
        {
            if (payload.TryGetProperty("payment", out var p) && p.TryGetProperty("entity", out var pe))
            {
                e.PaymentId = Str(pe, "id");
                e.OrderId = Str(pe, "order_id");
                e.Amount = Lng(pe, "amount");
                e.Currency = Str(pe, "currency");
                e.Status = Str(pe, "status");
                e.ErrorDescription = Str(pe, "error_description");
            }
            if (payload.TryGetProperty("order", out var o) && o.TryGetProperty("entity", out var oe))
            {
                e.OrderId ??= Str(oe, "id");
                if (e.Amount == 0) e.Amount = Lng(oe, "amount_paid");
            }
            if (payload.TryGetProperty("refund", out var r) && r.TryGetProperty("entity", out var re))
            {
                e.RefundId = Str(re, "id");
                e.RefundAmount = Lng(re, "amount");
                e.PaymentId ??= Str(re, "payment_id");
            }
        }
        return e;
    }

    /// <summary>
    /// Decides what to do with a verified webhook for the current order state. Pure, so repeat deliveries are safe:
    /// an order already in the target state yields <see cref="WebhookAction.Ignore"/>.
    /// </summary>
    public static WebhookDecision Decide(RazorpayEvent e, OrderSnapshot order)
    {
        if (order == null) return WebhookDecision.Ignore("order not found");

        switch (e.Event)
        {
            case "payment.captured":
            case "order.paid":
                if (order.IsPaidOrRefunded) return WebhookDecision.Ignore("already paid");
                if (e.Amount != order.TotalPaise) return WebhookDecision.Of(WebhookAction.AmountMismatch, 0, $"amount {e.Amount} != order {order.TotalPaise}");
                return WebhookDecision.Of(WebhookAction.MarkPaid);

            case "payment.authorized":
                if (order.IsPaidOrRefunded || order.IsAuthorized) return WebhookDecision.Ignore("already authorized or paid");
                if (e.Amount != order.TotalPaise) return WebhookDecision.Of(WebhookAction.AmountMismatch, 0, $"amount {e.Amount} != order {order.TotalPaise}");
                return WebhookDecision.Of(WebhookAction.MarkAuthorized);

            case "payment.failed":
                if (order.IsPaidOrRefunded) return WebhookDecision.Ignore("already paid");
                return WebhookDecision.Of(WebhookAction.NoteFailure, 0, e.ErrorDescription);

            case "refund.processed":
            case "refund.created":
                if (string.IsNullOrEmpty(e.RefundId) || order.KnownRefundIds.Contains(e.RefundId))
                    return WebhookDecision.Ignore("refund already recorded");
                var remaining = order.TotalPaise - order.RefundedPaise;
                if (remaining <= 0) return WebhookDecision.Ignore("nothing left to refund");
                var amt = Math.Min(e.RefundAmount, remaining);
                return amt >= remaining
                    ? WebhookDecision.Of(WebhookAction.RefundFull, amt)
                    : WebhookDecision.Of(WebhookAction.RefundPartial, amt);

            default:
                return WebhookDecision.Ignore("unhandled event " + e.Event);
        }
    }

    static string Str(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long Lng(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
}

public class RazorpayEvent
{
    public string Event { get; set; }
    public string PaymentId { get; set; }
    public string OrderId { get; set; }
    public long Amount { get; set; }
    public string Currency { get; set; }
    public string Status { get; set; }
    public string ErrorDescription { get; set; }
    public string RefundId { get; set; }
    public long RefundAmount { get; set; }
}

public class OrderSnapshot
{
    public long TotalPaise { get; set; }
    public long RefundedPaise { get; set; }
    public bool IsPaidOrRefunded { get; set; }
    public bool IsAuthorized { get; set; }
    public System.Collections.Generic.ISet<string> KnownRefundIds { get; set; } = new System.Collections.Generic.HashSet<string>();
}

public enum WebhookAction { Ignore, MarkPaid, MarkAuthorized, NoteFailure, RefundFull, RefundPartial, AmountMismatch }

public record WebhookDecision(WebhookAction Action, long AmountPaise, string Reason)
{
    public static WebhookDecision Ignore(string reason) => new(WebhookAction.Ignore, 0, reason);
    public static WebhookDecision Of(WebhookAction a, long amount = 0, string reason = null) => new(a, amount, reason);
}
