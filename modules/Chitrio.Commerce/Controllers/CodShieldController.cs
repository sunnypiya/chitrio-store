using Chitrio.Commerce.Core;
using Chitrio.Commerce.Models;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Security;
using Smartstore.Core.Stores;
using Smartstore.Imaging.Barcodes;
using Smartstore.Web.Controllers;

namespace Chitrio.Commerce.Controllers;

/// <summary>
/// COD shield pages: the buyer's advance by UPI QR (shop's own UPI ID), the owner's one-tap actions on a risky order
/// (from the Easy owner app) and the owner's COD shield settings in Easy mode.
/// </summary>
public class CodShieldController : PublicController
{
    private readonly SmartDbContext _db;
    private readonly CodShieldService _shield;
    private readonly IOrderProcessingService _orders;
    private readonly IBarcodeEncoder _barcode;

    public CodShieldController(SmartDbContext db, CodShieldService shield, IOrderProcessingService orders, IBarcodeEncoder barcode)
    {
        _db = db;
        _shield = shield;
        _orders = orders;
        _barcode = barcode;
    }

    bool IsHindi => Services.WorkContext.WorkingLanguage?.UniqueSeoCode == "hi";

    /// <summary>Country gate: the COD shield exists only where the country pack has it (India).</summary>
    async Task<bool> OffAsync() => !(await HttpContext.RequestServices.GetRequiredService<ChPack>().GetAsync()).CodShield;

    async Task<Order> FindByTokenAsync(string id, string t)
    {
        if (!Guid.TryParse(id, out var guid) || t.IsEmpty()) return null;
        var order = await _db.Orders.FirstOrDefaultAsync(x => x.OrderGuid == guid && !x.Deleted);
        var token = order?.GenericAttributes.Get<string>(Events.CodTokenKey);
        return token.HasValue() && RazorFree.FixedEquals(token, t) ? order : null;
    }

    // ------------------------------------------------------------------ buyer: advance by the shop's UPI

    [HttpGet, Route("cod/advance/{id}")]
    public async Task<IActionResult> Advance(string id, string t)
    {
        if (await OffAsync()) return NotFound();
        var order = await FindByTokenAsync(id, t);
        if (order == null) return NotFound();
        var ga = order.GenericAttributes;
        var adv = ga.Get<decimal>(CodShieldService.AdvanceKey);
        if (adv <= 0 || ga.Get<string>(CodShieldService.ActionKey) != CodRisk.ActAdvance) return RedirectToAction("CodConfirm", "Commerce", new { id, t });
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        if (!s.UpiReady) return RedirectToAction("CodConfirm", "Commerce", new { id, t });
        var m = new CodAdvanceModel
        {
            OrderGuid = order.OrderGuid.ToString("N"), Token = t, OrderNumber = order.GetOrderNumber(), Hindi = IsHindi,
            AdvanceText = Core.Money.Inr(adv).Replace(".00", ""), CollectText = Core.Money.Inr(order.OrderTotal - adv),
            UpiId = s.UpiId.Trim(), PayeeName = s.UpiPayeeName.NullEmpty() ?? Services.StoreContext.CurrentStore.Name,
            Sent = ga.Get<string>(Events.CodStateKey) == "advance-check",
        };
        m.Link = Upi.PayLink(m.UpiId, m.PayeeName, adv, "Advance order " + m.OrderNumber);
        m.QrSvg = _barcode.EncodeBarcode(new BarcodePayload(m.Link, BarcodeType.Qr)).GenerateSvg(new BarcodeSvgOptions { Margin = 2 });
        return View(m);
    }

    [HttpPost, Route("cod/advance/sent"), ValidateAntiForgeryToken]
    public async Task<IActionResult> AdvanceSent(string orderGuid, string t, string utr)
    {
        if (await OffAsync()) return NotFound();
        var order = await FindByTokenAsync(orderGuid, t);
        if (order == null) return NotFound();
        utr = (utr ?? "").Trim().Replace(" ", "");
        if (!Upi.IsValidUtr(utr))
        {
            NotifyError(IsHindi ? "UPI रेफ़रेंस 12 अंकों का होता है। भुगतान के बाद UPI ऐप में दिखेगा।" : "The UPI reference has 12 digits. Your UPI app shows it after paying.");
            return RedirectToAction(nameof(Advance), new { id = orderGuid, t });
        }
        var ga = order.GenericAttributes;
        if (ga.Get<string>(Events.CodStateKey) == "awaiting" && order.OrderStatus != OrderStatus.Cancelled)
        {
            ga.Set(Events.CodStateKey, "advance-check");
            ga.Set(CodShieldService.AdvanceUtrKey, utr);
            _db.OrderNotes.Add(order, $"COD shield: buyer says the advance of {Core.Money.Inr(ga.Get<decimal>(CodShieldService.AdvanceKey))} is paid by UPI, ref {utr}. Check your UPI app, then press Advance received.", false);
            await _db.SaveChangesAsync();
        }
        return RedirectToAction("CodConfirm", "Commerce", new { id = orderGuid, t });
    }

    // ------------------------------------------------------------------ owner (Easy app)

    async Task<bool> IsOwnerAsync()
    {
        var c = Services.WorkContext.CurrentCustomer;
        if (!c.IsRegistered()) return false;
        return await Services.Permissions.AuthorizeAsync("chitrioeasy") || await Services.Permissions.AuthorizeAsync(Permissions.Order.Update);
    }

    [HttpPost, Route("easy/cod/{id:int}/{act}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> OwnerAct(int id, string act)
    {
        if (await OffAsync()) return NotFound();
        if (!await IsOwnerAsync()) return Redirect("/login?returnUrl=" + Uri.EscapeDataString($"/easy/orders/{id}"));
        var o = await _db.Orders.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (o == null) return Redirect("/easy/orders");
        var who = Services.WorkContext.CurrentCustomer;
        await _shield.OwnerActAsync(o, act, who.Email ?? who.Username, _orders);
        return Redirect($"/easy/orders/{id}");
    }

    [HttpGet, Route("easy/cod")]
    public async Task<IActionResult> Settings()
    {
        if (await OffAsync()) return NotFound();
        if (!await IsOwnerAsync()) return Redirect("/login?returnUrl=%2Feasy%2Fcod");
        var storeId = Services.StoreContext.CurrentStore.Id;
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(storeId);
        var since = DateTime.UtcNow.AddDays(-30);
        var (ok, stopped) = await CodShieldService.SavedAsync(_db, since);
        ViewBag.Saved = (ok, stopped);
        ViewBag.Online = await _shield.OnlineRouteAsync(s, storeId);
        ViewBag.Hindi = Request.Cookies["chitrio_easy_lang"] != "en";
        ViewBag.Shop = Services.StoreContext.CurrentStore.Name;
        return View(s);
    }

    [HttpPost, Route("easy/cod"), ValidateAntiForgeryToken]
    public async Task<IActionResult> SettingsSave(bool on, string medium, string high, int hours, string noReply, decimal percent, decimal max, decimal advance)
    {
        if (await OffAsync()) return NotFound();
        if (!await IsOwnerAsync()) return Redirect("/login?returnUrl=%2Feasy%2Fcod");
        var storeId = Services.StoreContext.CurrentStore.Id;
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(storeId);
        s.CodShieldEnabled = on;
        s.CodShieldMediumAction = medium == CodRisk.ActNone ? CodRisk.ActNone : CodRisk.ActConfirm;
        s.CodShieldHighAction = high is CodRisk.ActConfirm or CodRisk.ActPrepaid or CodRisk.ActAdvance or CodRisk.ActBlock ? high : CodRisk.ActPrepaid;
        s.CodShieldConfirmHours = Math.Clamp(hours <= 0 ? 12 : hours, 1, 72);
        s.CodShieldNoReply = noReply == "cancel" ? "cancel" : "remind";
        s.CodShieldPrepaidPercent = Math.Clamp(percent, 0, 20);
        s.CodShieldPrepaidMax = Math.Clamp(max, 0, 1000);
        s.CodShieldAdvance = Math.Clamp(advance, 0, 2000);
        // One shop per install: save on the global scope, where the admin settings page saves too.
        await Services.SettingFactory.SaveSettingsAsync(s, Services.StoreContext.IsSingleStoreMode() ? 0 : storeId);
        await _db.SaveChangesAsync();
        return Redirect("/easy/cod?saved=1");
    }
}
