using Chitrio.Razorpay.Models;
using Chitrio.Razorpay.Services;
using Chitrio.Razorpay.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.ComponentModel;
using Smartstore.Core.Security;
using Smartstore.Web.Controllers;
using Smartstore.Web.Modelling.Settings;

namespace Chitrio.Razorpay.Controllers;

[Area("Admin")]
public class RazorpayAdminController : ModuleController
{
    [LoadSetting, AuthorizeAdmin]
    public IActionResult Configure(RazorpaySettings settings)
    {
        var model = MiniMapper.Map<RazorpaySettings, ConfigurationModel>(settings);
        model.WebhookUrl = Services.StoreContext.CurrentStore.GetBaseUrl().TrimEnd('/') + "/razorpay/webhook";
        model.ForThisCountry = HttpContext.RequestServices.GetRequiredService<ChPack>().Get().Razorpay;
        model.IsConfigured = RazorpayClient.IsConfigured(settings);
        model.IsLive = settings.KeyId?.Trim().StartsWith("rzp_live_") == true;
        model.HasWebhookSecret = settings.WebhookSecret.HasValue();
        // Never echo secrets back into the page.
        model.KeySecret = null;
        model.WebhookSecret = null;
        return View(model);
    }

    [HttpPost, SaveSetting, AuthorizeAdmin]
    public IActionResult Configure(ConfigurationModel model, RazorpaySettings settings)
    {
        if (!HttpContext.RequestServices.GetRequiredService<ChPack>().Get().Razorpay) return RedirectToAction(nameof(Configure));
        if (!ModelState.IsValid) return Configure(settings);
        if (model.KeyId.HasValue() && model.KeyId.Trim().StartsWith("rzp_live_"))
        {
            NotifyWarning(T("Plugins.Chitrio.Razorpay.LiveKeyWarning"));
        }
        var keepSecret = settings.KeySecret;
        var keepWebhook = settings.WebhookSecret;
        ModelState.Clear();
        MiniMapper.Map(model, settings);
        if (model.KeySecret.IsEmpty()) settings.KeySecret = keepSecret;
        if (model.WebhookSecret.IsEmpty()) settings.WebhookSecret = keepWebhook;
        settings.KeyId = settings.KeyId?.Trim();
        return RedirectToAction(nameof(Configure));
    }

    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> TestKeys([FromServices] RazorpayClient client)
    {
        var s = await Services.SettingFactory.LoadSettingsAsync<RazorpaySettings>(Services.StoreContext.CurrentStore.Id);
        if (!RazorpayClient.IsConfigured(s)) return Json(new { ok = false, message = "Add your Key ID and Key Secret first, then Save." });
        var err = await client.TestKeysAsync(s);
        return Json(new { ok = err == null, message = err == null ? (s.KeyId.StartsWith("rzp_live_") ? "Keys work (LIVE mode: real money)." : "Keys work (test mode).") : "Keys rejected: " + err });
    }
}
