using Chitrio.Easy.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Core;

namespace Chitrio.Easy.Services;

/// <summary>
/// Country side of the owner app (international build). India shops: nothing changes. Outside India the page gets the
/// shop's own currency (the store's primary currency in its own format), English only when the pack has no Hindi, and
/// links to the country pages of the locale module (tax, shipping, email) when that module is installed.
/// </summary>
public static class EasyCountry
{
    private static readonly (string Path, string Text)[] LocalePages =
    {
        ("chitrio/locale/tax", "Sales tax"),
        ("chitrio/locale/shipping", "Shipping rates"),
        ("chitrio/locale/email", "Email for order mails"),
    };

    public static PackGate Gate(HttpContext http) => http.RequestServices.GetRequiredService<ChPack>().Get();

    public static void Apply(EasyPage m, HttpContext http, ICommonServices services)
    {
        var gate = Gate(http);
        m.Gate = gate;
        if (gate.IsIndia) return;
        if (!gate.Hindi) m.Lang = EasyText.English;
        try
        {
            var cur = services.CurrencyService.PrimaryCurrency;
            m.CurrencyLabel = cur?.CurrencyCode.NullEmpty() ?? gate.Currency ?? "";
            m.MoneyFn = v => services.CurrencyService.CreateMoney(v, cur).ToString();
        }
        catch
        {
            m.CurrencyLabel = gate.Currency ?? "";
            m.MoneyFn = v => (gate.Currency ?? "") + " " + v.ToString("#,##0.00", System.Globalization.CultureInfo.InvariantCulture);
        }
        m.UtcOffsetMinutes = gate.UtcOffsetMinutes(DateTime.UtcNow);
        // Links only when the route really exists (the locale module may not be installed in this shop).
        try
        {
            var routes = http.RequestServices.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
                .Select(e => (e.RoutePattern.RawText ?? "").Trim('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in LocalePages)
            {
                if (routes.Contains(p.Path)) m.CountryLinks.Add(("/" + p.Path, TaxWord(gate, p.Text)));
            }
        }
        catch { /* no links */ }
    }

    static string TaxWord(PackGate gate, string text)
        => text == "Sales tax" && gate.Country != "US" ? (gate.Country == "CA" ? "GST / HST" : gate.Country == "AE" ? "VAT" : "Tax") : text;

    /// <summary>Digits for tel: and wa.me links. India: 91 + 10 digits (as before). Abroad: the pack's dial code for local numbers.</summary>
    public static string Phone(PackGate gate, string phone)
    {
        if (gate == null || gate.IsIndia) return EasyOrderFlow.WaPhone(phone);
        if (phone.IsEmpty()) return "";
        bool plus = phone.TrimStart().StartsWith('+');
        var d = new string(phone.Where(char.IsDigit).ToArray());
        var dial = new string((gate.Dial ?? "").Where(char.IsDigit).ToArray());
        if (plus || d.Length < 7) return d.Length >= 8 ? d : "";
        if (dial.Length > 0 && d.StartsWith(dial) && d.Length >= dial.Length + 8) return d;
        d = d.TrimStart('0');
        return d.Length >= 7 ? dial + d : "";
    }
}
