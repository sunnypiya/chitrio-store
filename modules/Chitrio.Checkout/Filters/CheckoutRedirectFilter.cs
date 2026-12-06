using Chitrio.Checkout.Controllers;
using Chitrio.Checkout.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Http;

namespace Chitrio.Checkout.Filters;

/// <summary>
/// Sends shoppers to the one-page checkout instead of the 5-step flow:
/// cart "Checkout" button, the "checkout as guest" login page and every old step page (GET).
/// Completed, PaymentCompleted and AJAX endpoints stay untouched.
/// </summary>
public class CheckoutRedirectFilter : IAsyncActionFilter
{
    static readonly HashSet<string> _steps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Index", "BillingAddress", "ShippingAddress", "ShippingMethod", "PaymentMethod", "Confirm"
    };

    private readonly ChitrioCheckoutSettings _settings;
    private readonly IUrlHelperFactory _urlHelperFactory;

    public CheckoutRedirectFilter(ChitrioCheckoutSettings settings, IUrlHelperFactory urlHelperFactory)
    {
        _settings = settings;
        _urlHelperFactory = urlHelperFactory;
    }

    static bool IsHandoff(HttpContext http)
    {
        try
        {
            return http.Session?.GetString(QuickCheckoutController.HandoffKey) == "1";
        }
        catch
        {
            return false;
        }
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!_settings.OnePageEnabled)
        {
            await next();
            return;
        }

        var controller = context.RouteData.Values["controller"] as string;
        var action = context.RouteData.Values["action"] as string;
        var isGet = HttpMethods.IsGet(context.HttpContext.Request.Method);
        string Target() => _urlHelperFactory.GetUrlHelper(context).RouteUrl(QuickCheckoutController.RouteName);

        if ("Checkout".EqualsNoCase(controller) && isGet && _steps.Contains(action ?? ""))
        {
            // Shops outside India, card / PayPal not taken on the one-page checkout: after our page the gateway's own
            // payment and confirm steps finish the order. Every other step still goes back to the one-page checkout.
            if (("PaymentMethod".EqualsNoCase(action) || "Confirm".EqualsNoCase(action)) && IsHandoff(context.HttpContext))
            {
                await next();
                return;
            }

            context.Result = new RedirectResult(Target());
            return;
        }

        if ("Identity".EqualsNoCase(controller) && "Login".EqualsNoCase(action) && isGet
            && context.HttpContext.Request.Query["checkoutAsGuest"].ToString().EqualsNoCase("true"))
        {
            context.Result = new RedirectResult(Target());
            return;
        }

        var executed = await next();

        // Cart "Checkout" button (POST /cart, startcheckout): it saves the cart first, then redirects to login or step 1.
        if ("ShoppingCart".EqualsNoCase(controller) && "StartCheckout".EqualsNoCase(action) && executed.Exception == null)
        {
            var goesToCheckout = executed.Result switch
            {
                RedirectToRouteResult r => r.RouteName.EqualsNoCase("Login") || r.RouteName.EqualsNoCase("Checkout"),
                RedirectToActionResult a => "Checkout".EqualsNoCase(a.ControllerName),
                _ => false
            };
            if (goesToCheckout)
            {
                executed.Result = new RedirectResult(Target());
            }
        }
    }
}
