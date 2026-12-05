using System.Net;
using System.Text;
using Chitrio.Checkout.Settings;
using Smartstore.Core.Configuration;
using Smartstore.Web.Models.Cart;

namespace Chitrio.Checkout.Services;

/// <summary>Builds wa.me links that open the shop's WhatsApp chat with the order already typed.</summary>
public static class WhatsAppOrder
{
    public static async Task<string> GetShopNumberAsync(ISettingService settingService)
    {
        var raw = await settingService.GetSettingByKeyAsync<string>("ChitrioStoreSettings.WhatsAppNumber", "");
        var d = new string(raw.EmptyNull().Where(char.IsDigit).ToArray());
        if (d.Length == 10) d = "91" + d;
        if (d.Length == 11 && d[0] == '0') d = "91" + d[1..];
        return d.Length >= 11 && d.Length <= 15 ? d : null;
    }

    public static string CleanStoreName(string name)
        => System.Text.RegularExpressions.Regex.Replace(name ?? "", @"\s*\(Demo\)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

    public static string Link(string number, string text) => $"https://wa.me/{number}?text={Uri.EscapeDataString(text)}";

    public static async Task<string> BuildCartUrlAsync(ISettingService settingService, ChitrioCheckoutSettings settings, ShoppingCartModel cart, string total, string storeName, bool hi)
    {
        if (!settings.OrderOnWhatsAppEnabled || cart == null) return null;
        var number = await GetShopNumberAsync(settingService);
        if (number == null) return null;

        var sb = new StringBuilder();
        sb.AppendLine(hi ? $"नमस्ते {CleanStoreName(storeName)}, मुझे ये ऑर्डर करना है:" : $"Hello {CleanStoreName(storeName)}, I would like to order:");
        var i = 0;
        foreach (var item in cart.Items.Where(x => x.Active))
        {
            i++;
            var attrs = item.AttributeInfo.HasValue() ? " (" + StripHtml(item.AttributeInfo) + ")" : "";
            sb.AppendLine($"{i}. {item.ProductName}{attrs} x {item.EnteredQuantity} = {item.Price?.SubTotal}");
        }
        if (total.HasValue()) sb.AppendLine((hi ? "कुल: " : "Total: ") + total);
        sb.AppendLine();
        sb.AppendLine(hi ? "नाम:" : "Name:");
        sb.Append(hi ? "पता और पिनकोड:" : "Address and pincode:");
        return Link(number, sb.ToString());
    }

    public static async Task<string> BuildProductUrlAsync(ISettingService settingService, ChitrioCheckoutSettings settings, string productName, string price, string productUrl, string storeName, bool hi)
    {
        if (!settings.OrderOnWhatsAppEnabled) return null;
        var number = await GetShopNumberAsync(settingService);
        if (number == null) return null;

        var p = price.HasValue() ? $" ({price})" : "";
        var text = hi
            ? $"नमस्ते {CleanStoreName(storeName)}, मुझे {productName}{p} ऑर्डर करना है।\n{productUrl}\nमात्रा: 1\nनाम:\nपता और पिनकोड:"
            : $"Hello {CleanStoreName(storeName)}, I would like to order {productName}{p}.\n{productUrl}\nQuantity: 1\nName:\nAddress and pincode:";
        return Link(number, text);
    }

    static string StripHtml(string s)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(s.Replace("<br />", ", ").Replace("<br>", ", "), "<[^>]+>", "");
        return WebUtility.HtmlDecode(t).Trim().Trim(',').Trim();
    }
}
