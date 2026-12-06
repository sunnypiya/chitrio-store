using Chitrio.Commerce.Core;
using Chitrio.Commerce.Filters;
using Chitrio.Commerce.Models;
using Chitrio.Commerce.Providers;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.ComponentModel;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Security;
using Smartstore.Web.Controllers;
using Smartstore.Web.Modelling.Settings;

namespace Chitrio.Commerce.Controllers;

[Area("Admin")]
public class CommerceAdminController : ModuleController
{
    private readonly SmartDbContext _db;
    private readonly ISettingService _settingService;
    private readonly GstInvoiceService _gst;
    private readonly CourierService _courier;
    private readonly DeliveryService _delivery;
    private readonly IPaymentService _paymentService;
    private readonly Smartstore.Pdf.IPdfConverter _pdf;

    public CommerceAdminController(SmartDbContext db, ISettingService settingService, GstInvoiceService gst, CourierService courier, DeliveryService delivery,
        IPaymentService paymentService, Smartstore.Pdf.IPdfConverter pdf)
    {
        _paymentService = paymentService;
        _pdf = pdf;
        _db = db;
        _settingService = settingService;
        _gst = gst;
        _courier = courier;
        _delivery = delivery;
    }

    int StoreId => Services.StoreContext.CurrentStore.Id;

    /// <summary>Country gate for this request (India shops: everything on).</summary>
    Task<PackGate> GateAsync() => HttpContext.RequestServices.GetRequiredService<ChPack>().GetAsync();

    [LoadSetting, AuthorizeAdmin]
    public async Task<IActionResult> Configure(CommerceSettings settings)
    {
        var model = MiniMapper.Map<CommerceSettings, ConfigurationModel>(settings);
        model.ShiprocketPassword = null; // never sent back to the browser
        model.CodShieldIsOn = settings.CodShieldEnabled;
        model.Gate = await GateAsync();
        await FillStatusAsync(model, settings);
        return View(model);
    }

    [HttpPost, SaveSetting, AuthorizeAdmin]
    public async Task<IActionResult> Configure(ConfigurationModel model, CommerceSettings settings)
    {
        // Outside India this page has no form (nothing here applies to the shop's country): never overwrite settings from an empty post.
        if (!(await GateAsync()).AnyIndiaCommerce) return RedirectToAction(nameof(Configure));
        if (model.UpiId.HasValue() && !Upi.IsValidVpa(model.UpiId)) NotifyWarning("UPI ID looks wrong. It should look like shopname@okicici.");
        if (model.Gstin.HasValue() && !Gstin.IsValid(model.Gstin)) NotifyWarning("GSTIN is not valid (15 characters, checksum). Invoices will be a Bill of Supply until it is fixed.");
        if (model.OriginPincode.HasValue() && !Pincode.IsValid(model.OriginPincode)) NotifyWarning("Pickup pincode must have 6 digits.");
        PincodeRules.Parse(model.SelfDeliveryPincodes, out var errors);
        if (errors.Count > 0) NotifyWarning("These pincode entries were skipped: " + string.Join(", ", errors.Take(10)));

        var keepPassword = settings.ShiprocketPassword;
        var oldEmail = settings.ShiprocketEmail;
        ModelState.Clear();
        MiniMapper.Map(model, settings);
        if (model.ShiprocketPassword.IsEmpty()) settings.ShiprocketPassword = keepPassword;
        if (settings.ShiprocketWebhookToken.IsEmpty()) settings.ShiprocketWebhookToken = Guid.NewGuid().ToString("N");
        settings.Gstin = Gstin.Normalize(settings.Gstin).NullEmpty();
        settings.UpiId = settings.UpiId?.Trim();
        if (!string.Equals(oldEmail, settings.ShiprocketEmail, StringComparison.OrdinalIgnoreCase) || model.ShiprocketPassword.HasValue()) ShiprocketApi.ClearTokenCache();
        DeliveryService.ClearCache();

        // The COD fee lives on the built-in Cash on Delivery method.
        await _settingService.ApplySettingAsync("CashOnDeliveryPaymentSettings.AdditionalFee", settings.CodFee, 0);
        await _settingService.ApplySettingAsync("CashOnDeliveryPaymentSettings.AdditionalFeePercentage", false, 0);
        await _db.SaveChangesAsync();

        NotifySuccess(T("Admin.Common.DataSuccessfullySaved"));
        return RedirectToAction(nameof(Configure));
    }

    async Task FillStatusAsync(ConfigurationModel model, CommerceSettings s)
    {
        var pay = await Services.SettingFactory.LoadSettingsAsync<PaymentSettings>(StoreId);
        var ship = await Services.SettingFactory.LoadSettingsAsync<ShippingSettings>(StoreId);
        model.UpiReady = s.UpiReady;
        model.UpiActive = pay.ActivePaymentMethodSystemNames.Contains(UpiQrProvider.SystemName);
        model.CodActive = pay.ActivePaymentMethodSystemNames.Contains(PaymentRulesFilter.CodSystemName);
        model.ShippingActive = ship.ActiveShippingRateComputationMethodSystemNames.Contains(PincodeShippingProvider.SystemName);
        model.ShiprocketReady = s.ShiprocketReady;
        model.RazorpayReady = (await _settingService.GetSettingByKeyAsync<string>("RazorpaySettings.KeyId", null, StoreId, true)).HasValue()
            && (await _settingService.GetSettingByKeyAsync<string>("RazorpaySettings.KeySecret", null, StoreId, true)).HasValue();
        model.WebhookUrl = Services.StoreContext.CurrentStore.GetBaseUrl().TrimEnd('/') + "/courier/webhook";
        model.DocTypeText = s.DocType == GstDocType.TaxInvoice ? "Tax Invoice (CGST + SGST / IGST)" : "Bill of Supply (no GST charged)";
        PincodeRules.Parse(s.SelfDeliveryPincodes, out var errs);
        model.PincodeErrors = errs;
    }

    /// <summary>One-tap switch on: UPI QR + COD as payment methods, delivery by pincode as the shipping rate (replaces Fixed Rate).</summary>
    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> SwitchOn(string what)
    {
        var gate = await GateAsync();
        if ((what == "upi" && !gate.Upi) || (what == "cod" && !gate.CodAllowed) || (what == "shipping" && !gate.Pincode)) return RedirectToAction(nameof(Configure));
        if (what is "upi" or "cod")
        {
            var pay = await Services.SettingFactory.LoadSettingsAsync<PaymentSettings>(StoreId);
            var name = what == "upi" ? UpiQrProvider.SystemName : PaymentRulesFilter.CodSystemName;
            if (!pay.ActivePaymentMethodSystemNames.Contains(name)) pay.ActivePaymentMethodSystemNames.Add(name);
            await Services.SettingFactory.SaveSettingsAsync(pay);
        }
        else if (what == "shipping")
        {
            var ship = await Services.SettingFactory.LoadSettingsAsync<ShippingSettings>(StoreId);
            ship.ActiveShippingRateComputationMethodSystemNames.Remove("Shipping.FixedRate");
            if (!ship.ActiveShippingRateComputationMethodSystemNames.Contains(PincodeShippingProvider.SystemName))
                ship.ActiveShippingRateComputationMethodSystemNames.Add(PincodeShippingProvider.SystemName);
            await Services.SettingFactory.SaveSettingsAsync(ship);
        }
        await _db.SaveChangesAsync();
        NotifySuccess("Switched on.");
        return RedirectToAction(nameof(Configure));
    }

    [HttpPost, AuthorizeAdmin]
    public async Task<IActionResult> TestCourier(string pin)
    {
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(StoreId);
        if (!s.ShiprocketReady) return Json(new { ok = false, message = "Add the Shiprocket API user email, password and your pickup pincode first." });
        try
        {
            var api = _delivery.CreateApi(s);
            await api.GetTokenAsync(forceNew: true);
            var q = await api.ServiceabilityAsync(s.OriginPincode, Pincode.IsValid(pin) ? pin : "110001", s.DefaultWeightKg, true);
            return Json(new { ok = true, message = q.Available ? $"Connected. {q.Courier}: Rs {q.Rate:0.##}, {q.Days} days, COD {(q.Cod ? "yes" : "no")}." : "Connected, but no courier serves that pincode." });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, message = ex.Message });
        }
    }

    // ------------------------------------------------------------------ order actions

    [Permission(Permissions.Order.Read)]
    public async Task<IActionResult> Invoice(int id, bool html = false)
    {
        if (!(await GateAsync()).Gst) return NotFound();
        var order = await _gst.LoadOrderAsync(orderId: id);
        if (order == null) return NotFound();
        var model = await _gst.BuildAsync(order, await InvoiceHelper.PaymentNameAsync(HttpContext.RequestServices.GetService(typeof(Smartstore.Engine.Modularity.ModuleManager)) as Smartstore.Engine.Modularity.ModuleManager, _paymentService, order), Services.StoreContext.CurrentStore.Name);
        var page = await InvokeViewAsync("GstInvoice", model);
        return await InvoiceHelper.ToResultAsync(this, _pdf, model, page, html);
    }

    [HttpPost, Permission(Permissions.Order.Update)]
    public async Task<IActionResult> BuyerGstin(int id, string gstin)
    {
        var order = await _db.Orders.FindByIdAsync(id);
        if (order == null) return NotFound();
        var g = Gstin.Normalize(gstin);
        if (g.HasValue() && !Gstin.IsValid(g)) { NotifyError("Buyer GSTIN is not valid."); return RedirectToOrder(id); }
        if (order.GenericAttributes.Get<string>(GstInvoiceService.InvoiceNoKey).HasValue()) NotifyWarning("The invoice number stays the same; the PDF now shows the buyer GSTIN.");
        order.GenericAttributes.Set(GstInvoiceService.BuyerGstinKey, g.NullEmpty());
        _db.OrderNotes.Add(order, g.HasValue() ? "Buyer GSTIN set: " + g : "Buyer GSTIN removed.");
        await _db.SaveChangesAsync();
        return RedirectToOrder(id);
    }

    [HttpPost, Permission(Permissions.Order.Update)]
    public async Task<IActionResult> CodState(int id, string state)
    {
        var order = await _db.Orders.FindByIdAsync(id);
        if (order == null || state is not ("confirmed" or "declined")) return NotFound();
        order.GenericAttributes.Set(Events.CodStateKey, state);
        _db.OrderNotes.Add(order, state == "confirmed" ? "COD order confirmed by the shop (call / WhatsApp)." : "COD order marked as fake / not confirmed by the shop.");
        await _db.SaveChangesAsync();
        return RedirectToOrder(id);
    }

    [HttpPost, Permission(Permissions.Order.EditShipment)]
    public async Task<IActionResult> BookCourier(int id)
    {
        if (!(await GateAsync()).Shiprocket) return NotFound();
        var order = await _gst.LoadOrderAsync(orderId: id);
        if (order == null) return NotFound();
        if (order.GenericAttributes.Get<string>(Events.CodStateKey) == "awaiting")
        {
            NotifyWarning("This COD order is not confirmed yet. Confirm it first (call the buyer), then book the courier.");
            return RedirectToOrder(id);
        }
        try
        {
            var awb = await _courier.BookAsync(order);
            NotifySuccess("Courier booked. AWB " + awb);
        }
        catch (Exception ex)
        {
            Logger.Error(ex);
            NotifyError("Courier booking failed: " + ex.Message);
        }
        return RedirectToOrder(id);
    }

    [HttpPost, Permission(Permissions.Order.Read)]
    public async Task<IActionResult> TrackCourier(int id)
    {
        var order = await _db.Orders.FindByIdAsync(id);
        if (order == null) return NotFound();
        try
        {
            var t = await _courier.RefreshAsync(order);
            NotifyInfo("Courier status: " + (t?.Status ?? "not booked"));
        }
        catch (Exception ex) { NotifyError(ex.Message); }
        return RedirectToOrder(id);
    }

    IActionResult RedirectToOrder(int id) => RedirectToAction("Edit", "Order", new { id, area = "Admin" });
}
