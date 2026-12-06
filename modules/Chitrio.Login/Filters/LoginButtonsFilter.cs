using Chitrio.Login.Models;
using Chitrio.Login.Services;
using Chitrio.Login.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core;
using Smartstore.Core.Identity;
using Smartstore.Core.Widgets;

namespace Chitrio.Login.Filters;

/// <summary>
/// Puts "Continue with Google" and "Login with mobile OTP" on the login page (next to the other sign-in buttons), on the
/// register page (above the form) and on the one-page checkout for guests ("Login to fill your address").
/// Shown only when the module has the broker's public key and the broker says the method is on.
/// </summary>
public class LoginButtonsFilter : IAsyncActionFilter
{
    private readonly ChitrioLoginSettings _settings;
    private readonly IWidgetProvider _widgets;
    private readonly IWorkContext _workContext;
    private readonly BrokerStatus _status;

    private readonly ChPack _pack;

    public LoginButtonsFilter(ChitrioLoginSettings settings, IWidgetProvider widgets, IWorkContext workContext, BrokerStatus status, ChPack pack)
    {
        _pack = pack;
        _settings = settings; _widgets = widgets; _workContext = workContext; _status = status;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();
        if (executed.Exception != null || executed.Result is not ViewResult || !_settings.Enabled || string.IsNullOrWhiteSpace(_settings.PublicKeys)) return;
        var req = context.HttpContext.Request;
        if (!HttpMethods.IsGet(req.Method)) return;

        var controller = context.RouteData.Values["controller"] as string;
        var action = context.RouteData.Values["action"] as string;
        string place = null, zone = null, returnUrl = null;
        if ("Identity".EqualsNoCase(controller) && "Login".EqualsNoCase(action) && _settings.ShowOnLogin)
        {
            place = "login"; zone = "external_auth_buttons"; returnUrl = req.Query["returnUrl"];
        }
        else if ("Identity".EqualsNoCase(controller) && "Register".EqualsNoCase(action) && _settings.ShowOnRegister)
        {
            place = "register"; zone = "main_column_before"; returnUrl = req.Query["returnUrl"];
        }
        else if ("QuickCheckout".EqualsNoCase(controller) && "Index".EqualsNoCase(action) && _settings.ShowOnCheckout)
        {
            place = "checkout"; zone = "main_column_before"; returnUrl = req.Path + req.QueryString;
        }
        if (place == null || _workContext.CurrentCustomer?.IsRegistered() == true) return;

        var (google, otp) = await _status.GetAsync(_settings, req.Host.Host.ToLowerInvariant());
        google &= _settings.GoogleEnabled;
        otp &= _settings.OtpEnabled;
        // Country gate: mobile OTP is sent to Indian numbers only. Abroad the buyer logs in with email + password or Google.
        if (otp && !(await _pack.GetAsync()).IsIndia) otp = false;
        if (!google && !otp) return;

        _widgets.RegisterWidget(zone, new PartialViewWidget("_ChitrioLoginButtons", new LoginButtonsModel
        {
            Hi = string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase),
            Google = google,
            Otp = otp,
            Place = place,
            ReturnUrl = AssertionVerifier.SafeReturnPath(returnUrl),
            StartUrl = "/chitrio/login/start",
        }, "Chitrio.Login"));
    }
}
