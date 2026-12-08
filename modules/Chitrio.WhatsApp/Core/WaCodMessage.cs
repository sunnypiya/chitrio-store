using System;
using System.Linq;

namespace Chitrio.WhatsApp.Core;

/// <summary>
/// The buyer's COD message as the WhatsApp template shows it, and the link the buyer's reply goes to.
/// Pure code (no Smartstore types), unit tested.
/// </summary>
public static class WaCodMessage
{
    public const string ConfirmPath = "/cod/confirm/", AnswerPath = "/cod/answer/";
    public const string ConfirmTemplate = "chitrio_store_cod_confirm";

    /// <summary>
    /// The shop address Chitrio posts the buyer's WhatsApp reply to (1 = yes, 2 = no): the order's confirm link with
    /// /cod/confirm/ replaced by /cod/answer/ (same order id, same ?t= token, never an &amp;a= pick). Null when the link is not a confirm link.
    /// </summary>
    public static string AnswerLink(string confirmLink)
    {
        var link = (confirmLink ?? "").Trim();
        int i = link.IndexOf(ConfirmPath, StringComparison.Ordinal);
        if (i < 0) return null;
        link = link[..i] + AnswerPath + link[(i + ConfirmPath.Length)..];
        int a = link.IndexOf("&a=", StringComparison.Ordinal);
        if (a >= 0)
        {
            int end = link.IndexOf('&', a + 1);
            link = end < 0 ? link[..a] : link[..a] + link[end..];
        }
        return link;
    }

    /// <summary>True when the buyer answers this kind by replying 1 / 2 on WhatsApp (reply buttons, no link in the message).</summary>
    public static bool ByReply(string kind) => kind is not ("prepaid" or "advance");

    /// <summary>
    /// kind: confirm | prepaid | advance | reminder. Params: {{1}} name, {{2}} order no, {{3}} total, {{4}} shop, {{5}} saving or advance.
    /// The plain confirm question and the reminder are the same template: the buyer replies 1 (confirm) or 2 (cancel).
    /// </summary>
    public static (string Template, string Text, string[] Buttons) Render(string kind, bool hi, string name, string number, string total, string shop, string amount)
    {
        name = !string.IsNullOrWhiteSpace(name) ? name : (hi ? "जी" : "there");
        return (kind, hi) switch
        {
            ("prepaid", false) => ("chitrio_store_cod_prepaid", $"Hi {name}, your Cash on Delivery order #{number} of {total} from {shop} is ready to confirm.\nPay online now and save {amount}, or confirm Cash on Delivery.", new[] { "Pay online and save", "Confirm COD" }),
            ("prepaid", true) => ("chitrio_store_cod_prepaid", $"नमस्ते {name}, {shop} से आपका कैश ऑन डिलीवरी ऑर्डर #{number} ({total}) पक्का करना है.\nअभी ऑनलाइन भुगतान करें और {amount} बचाएं, या कैश ऑन डिलीवरी पक्का करें.", new[] { "ऑनलाइन दें, बचत पाएं", "COD पक्का करें" }),
            ("advance", false) => ("chitrio_store_cod_advance", $"Hi {name}, to send your Cash on Delivery order #{number} of {total} from {shop}, please pay a small advance of {amount}.\nPay the rest in cash at delivery.", new[] { "Pay advance", "Cancel order" }),
            ("advance", true) => ("chitrio_store_cod_advance", $"नमस्ते {name}, {shop} से आपका कैश ऑन डिलीवरी ऑर्डर #{number} ({total}) भेजने के लिए {amount} का छोटा एडवांस दें.\nबाकी डिलीवरी पर नकद दें.", new[] { "एडवांस दें", "ऑर्डर रद्द करें" }),
            (_, true) => (ConfirmTemplate, $"नमस्ते {name}, {shop} पर आपका कैश ऑन डिलीवरी ऑर्डर #{number} ({total}) पक्का करना है.\nऑर्डर पक्का करने के लिए 1 लिखें.\nरद्द करने के लिए 2 लिखें.", new[] { "1 पक्का करें", "2 रद्द करें" }),
            _ => (ConfirmTemplate, $"Hi {name}, please confirm your Cash on Delivery order #{number} of {total} at {shop}.\nReply 1 to confirm the order.\nReply 2 to cancel it.", new[] { "1 Confirm order", "2 Cancel order" }),
        };
    }

    /// <summary>The buttons as the test-mode order note lists them: reply buttons as they are, link buttons with their link.</summary>
    public static string ButtonsNote(string kind, string[] buttons, string link, string confirmLink, string cancelLink)
    {
        if (ByReply(kind))
            return string.Join(" ", buttons.Select(b => $"[{b}]")) + " (reply buttons: the buyer answers 1 or 2 on WhatsApp)";
        var urls = kind == "prepaid" ? new[] { link, confirmLink } : new[] { link, cancelLink };
        return string.Join(" | ", buttons.Select((b, i) => $"[{b}] {(i < urls.Length ? urls[i] : link)}"));
    }
}
