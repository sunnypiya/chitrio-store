using Microsoft.AspNetCore.Http;
using Smartstore.Caching;
using Smartstore.Core;
using Smartstore.Core.Checkout.Tax;
using Smartstore.Core.Common.Services;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Localization;
using Smartstore.Core.Security;
using Smartstore.Core.Stores;
using Smartstore.Core.Web;
using Smartstore.Engine;
using Smartstore.Net;

namespace Chitrio.Storefront.Services;

/// <summary>
/// One buyer = one guest session. Smartstore can match a visitor WITHOUT a visitor cookie to an existing guest by
/// "client ident" (IP + browser + language + platform), and in that case it never sets a cookie. On mobile networks many
/// buyers share one IP (carrier NAT) and the same phone browser, so two strangers could share one cart, one checkout
/// address and one language. For real page views and for every write (add to cart, checkout, language switch) we give
/// such a visitor a NEW guest with its own visitor cookie. Bots, logged-in users and cookie-carrying guests are untouched.
/// </summary>
public class ChitrioWorkContextSource : DefaultWorkContextSource
{
    public ChitrioWorkContextSource(
        SmartDbContext db,
        IHttpContextAccessor httpContextAccessor,
        ILanguageResolver languageResolver,
        IStoreContext storeContext,
        ICustomerService customerService,
        Lazy<ITaxService> taxService,
        Lazy<ICurrencyService> currencyService,
        TaxSettings taxSettings,
        ICacheManager cache,
        IUserAgent userAgent,
        IWebHelper webHelper,
        IOverloadProtector overloadProtector,
        IApplicationContext appContext)
        : base(db, httpContextAccessor, languageResolver, storeContext, customerService, taxService, currencyService,
              taxSettings, cache, userAgent, webHelper, overloadProtector, appContext)
    {
    }

    protected override async Task<(Customer, Customer)> ResolveCurrentCustomerCoreAsync(DetectCustomerContext context)
    {
        var result = await base.ResolveCurrentCustomerCoreAsync(context);
        var customer = result.Item1;

        if (customer != null && customer.DetectedByClientIdent && result.Item2 == null && NeedsOwnSession(context.HttpContext))
        {
            // Fresh guest + visitor cookie (no client ident, so nobody else can be matched to it by IP).
            return (await CreateGuestCustomerAsync(null), null);
        }

        return result;
    }

    static bool NeedsOwnSession(HttpContext http)
    {
        var req = http?.Request;
        if (req == null) return false;
        if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method)) return true;
        var path = req.Path.Value ?? string.Empty;
        if (path.Contains("/cart", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/checkout", StringComparison.OrdinalIgnoreCase)
            || path.Contains("set-language", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return req.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }
}
