using System.Net;
using System.Text;
using System.Text.Json;
using Smartstore.Core.Checkout.Orders;

namespace Chitrio.WhatsApp.Services;

/// <summary>
/// Reads the COD shield result that Chitrio.Commerce stores on the order (GenericAttributes, no code reference) for the
/// owner's one-tap page and the buyer's WhatsApp confirm message.
/// </summary>
public static class WaCod
{
    public const string StateKey = "Chitrio.Cod.State", RiskKey = "Chitrio.Cod.Risk", ScoreKey = "Chitrio.Cod.RiskScore", WhyKey = "Chitrio.Cod.RiskWhy",
        ActionKey = "Chitrio.Cod.Action", LinkKey = "Chitrio.Cod.ConfirmUrl", RemindKey = "Chitrio.Cod.RemindedUtc", PrepaidOffKey = "Chitrio.Cod.PrepaidOff",
        AdvanceKey = "Chitrio.Cod.AdvanceDue";

    /// <summary>A risky COD order waiting for the buyer: no "accept" before the buyer (or the owner, after a call) confirms.</summary>
    public static bool Hold(Order o)
    {
        var ga = o.GenericAttributes;
        var action = ga.Get<string>(ActionKey);
        return o.OrderStatus == OrderStatus.Pending && action.HasValue() && action != "none"
            && ga.Get<string>(StateKey) is "awaiting" or "advance-check" or "prepay";
    }

    static string H(string s) => WebUtility.HtmlEncode(s ?? "");

    public static List<(int Points, string En, string Hi)> Reasons(string json)
    {
        var list = new List<(int, string, string)>();
        if (!json.HasValue()) return list;
        try
        {
            foreach (var a in JsonSerializer.Deserialize<string[][]>(json) ?? Array.Empty<string[]>())
                if (a.Length >= 4) list.Add((int.TryParse(a[1], out var p) ? p : 0, a[2], a[3]));
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>The risk card on the owner's one-tap page. <paramref name="confirmAction"/> = form URL for "buyer confirmed on call".</summary>
    public static string Card(Order o, bool hi, string confirmAction)
    {
        var ga = o.GenericAttributes;
        var level = ga.Get<string>(RiskKey);
        if (!level.HasValue()) return "";
        string T(string h, string en) => hi ? h : en;
        var (bg, fg, name) = level switch
        {
            "high" => ("#fde3e0", "#b3261e", T("ज़्यादा जोखिम", "High risk")),
            "medium" => ("#fff4d6", "#8a5a00", T("मध्यम जोखिम", "Medium risk")),
            _ => ("#dcfce7", "#14532d", T("कम जोखिम", "Low risk")),
        };
        var sb = new StringBuilder($"<div class=\"card\"><b>COD {T("जांच", "check")}</b> <span class=\"pill\" style=\"background:{bg};color:{fg}\">{H(name)}</span>");
        var rs = Reasons(ga.Get<string>(WhyKey));
        if (rs.Count > 0)
        {
            sb.Append("<ul style=\"margin:6px 0 0;padding-left:18px;font-size:14px\">");
            foreach (var r in rs.Take(5)) sb.Append($"<li{(r.Points < 0 ? " style=\"color:#14532d\"" : "")}>{H(hi ? r.Hi : r.En)}</li>");
            sb.Append("</ul>");
        }
        var state = ga.Get<string>(StateKey);
        string st = state switch
        {
            "awaiting" => T("ग्राहक की पुष्टि का इंतज़ार. तब तक ऑर्डर पैक न करें.", "Waiting for the buyer to confirm. Do not pack it yet."),
            "advance-check" => T("ग्राहक ने एडवांस भेजा बताया. अपना UPI ऐप देखें.", "Buyer says the advance is paid. Check your UPI app."),
            "prepay" => T("ग्राहक ऑनलाइन भुगतान कर रहा है.", "Buyer is paying online."),
            "confirmed" => T("ग्राहक ने पक्का किया ✓", "Buyer confirmed ✓"),
            "declined" or "expired" => T("रोका गया.", "Stopped."),
            _ => null
        };
        if (st != null) sb.Append($"<p style=\"margin:8px 0 0;font-weight:600\">{H(st)}</p>");
        if (confirmAction != null)
            sb.Append($"<form method=\"post\" action=\"{H(confirmAction)}\"><input type=\"hidden\" name=\"step\" value=\"codok\"><button class=\"btn ghost\" style=\"margin-top:10px;width:100%\" type=\"submit\">{H(T("ग्राहक ने कॉल पर पक्का किया", "Buyer confirmed on call"))}</button></form>");
        return sb.Append("</div>").ToString();
    }

    // ------------------------------------------------------------------ buyer message

    /// <summary>The buyer's COD message as the WhatsApp template will show it: see <see cref="Core.WaCodMessage.Render"/>.</summary>
    public static (string Template, string Text, string[] Buttons) Render(string kind, bool hi, string name, string number, string total, string shop, string amount)
        => Core.WaCodMessage.Render(kind, hi, name, number, total, shop, amount);
}
