using Chitrio.Commerce.Core;
using Chitrio.Commerce.Filters;
using Chitrio.Commerce.Models;
using Chitrio.Commerce.Providers;
using Chitrio.Commerce.Services;
using Chitrio.Commerce.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Data;
using Smartstore.Web.Components;

namespace Chitrio.Commerce.Components;

public class ChPincodeViewComponent : SmartViewComponent
{
    private readonly ChPack _pack;
    public ChPincodeViewComponent(ChPack pack) => _pack = pack;

    public async Task<IViewComponentResult> InvokeAsync(string place)
    {
        if (!(await _pack.GetAsync()).Pincode) return Empty();
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(Services.StoreContext.CurrentStore.Id);
        if (place == "product" && !s.PincodeBoxOnProduct) return Empty();
        if (place == "cart" && !s.PincodeBoxOnCart) return Empty();
        var me = Services.WorkContext.CurrentCustomer;
        var pin = me?.ShippingAddress?.ZipPostalCode;
        if (!Pincode.IsValid(pin)) pin = me?.GenericAttributes.Get<string>(PincodeShippingProvider.SavedPinKey);
        return View(new PincodeWidgetModel { Place = place, SavedPin = Pincode.IsValid(pin) ? Pincode.Normalize(pin) : null });
    }
}

public class ChOrderExtrasViewComponent : SmartViewComponent
{
    private readonly SmartDbContext _db;
    private readonly ChPack _pack;
    public ChOrderExtrasViewComponent(SmartDbContext db, ChPack pack) { _db = db; _pack = pack; }

    public async Task<IViewComponentResult> InvokeAsync(string place)
    {
        var customer = Services.WorkContext.CurrentCustomer;
        Order order;
        if (place == "details")
        {
            var id = Convert.ToInt32(RouteData.Values["id"] ?? 0);
            order = await _db.Orders.FirstOrDefaultAsync(x => x.Id == id && x.CustomerId == customer.Id && !x.Deleted);
        }
        else
        {
            var since = DateTime.UtcNow.AddHours(-3);
            order = await _db.Orders.Where(x => x.CustomerId == customer.Id && !x.Deleted && x.CreatedOnUtc > since)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        }
        if (order == null) return Empty();

        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var ga = order.GenericAttributes;
        var awb = ga.Get<string>(CourierService.AwbKey);
        var gate = await _pack.GetAsync();
        var model = new OrderExtrasModel
        {
            OrderGuid = order.OrderGuid.ToString("N"),
            OrderNumber = order.GetOrderNumber(),
            Hindi = Services.WorkContext.WorkingLanguage?.UniqueSeoCode == "hi",
            OnCompletedPage = place == "completed",
            ShowInvoice = gate.Gst && s.BuyerCanDownloadInvoice && place == "details" && order.OrderStatus != OrderStatus.Cancelled,
            InvoiceTitle = s.DocType == GstDocType.TaxInvoice ? "Tax invoice" : "Bill",
            UpiPending = gate.Upi && order.PaymentMethodSystemName == UpiQrProvider.SystemName && order.PaymentStatus == PaymentStatus.Pending
                && order.OrderStatus != OrderStatus.Cancelled && ga.Get<DateTime?>("Chitrio.Upi.BuyerSaysPaid") == null,
            CodAwaiting = gate.CodShield && order.PaymentMethodSystemName == PaymentRulesFilter.CodSystemName && ga.Get<string>(Events.CodStateKey) == "awaiting",
            CodConfirmUrl = ga.Get<string>(Events.CodConfirmUrlKey),
            CodOffer = ga.Get<string>(CodShieldService.ActionKey) is "prepaid" or "advance" ? ga.Get<string>(CodShieldService.ActionKey) : null,
            CodOfferAmount = Core.Money.Inr(ga.Get<decimal>(ga.Get<string>(CodShieldService.ActionKey) == "advance" ? CodShieldService.AdvanceKey : CodShieldService.PrepaidOffKey)).Replace(".00", ""),
            TrackingUrl = gate.Shiprocket && awb.HasValue() ? ShiprocketApi.TrackingUrl(awb) : null,
            CourierStatus = ga.Get<string>(CourierService.StatusKey)
        };
        if (!model.ShowInvoice && !model.UpiPending && !model.CodAwaiting && model.TrackingUrl == null) return Empty();
        return View(model);
    }
}

public class ChAdminOrderViewComponent : SmartViewComponent
{
    private readonly SmartDbContext _db;
    private readonly ChPack _pack;
    public ChAdminOrderViewComponent(SmartDbContext db, ChPack pack) { _db = db; _pack = pack; }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var id = Convert.ToInt32(RouteData.Values["id"] ?? 0);
        var order = await _db.Orders.Include(x => x.ShippingAddress).Include(x => x.BillingAddress).FirstOrDefaultAsync(x => x.Id == id);
        if (order == null) return Empty();
        var s = await Services.SettingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var ga = order.GenericAttributes;
        var addr = order.ShippingAddress ?? order.BillingAddress;
        var gate = await _pack.GetAsync();
        // Outside India only the blocks of the shop's country pack are shown; nothing to show = no panel at all.
        var codState = gate.CodShield ? ga.Get<string>(Events.CodStateKey) : null;
        if (!gate.Gst && !gate.Shiprocket && !gate.Upi && codState.IsEmpty()) return Empty();
        return View(new AdminOrderPanelModel
        {
            India = gate.IsIndia, ShowGst = gate.Gst, ShowCourier = gate.Shiprocket, ShowUpi = gate.Upi,
            OrderId = order.Id,
            PaymentMethod = order.PaymentMethodSystemName,
            IsCod = order.PaymentMethodSystemName == PaymentRulesFilter.CodSystemName,
            IsUpi = gate.Upi && order.PaymentMethodSystemName == UpiQrProvider.SystemName,
            IsPaid = order.PaymentStatus == PaymentStatus.Paid,
            CodState = codState,
            CodConfirmUrl = ga.Get<string>(Events.CodConfirmUrlKey),
            BuyerPhone = addr?.PhoneNumber,
            UpiUtr = ga.Get<string>("Chitrio.Upi.Utr"),
            UpiBuyerSaysPaid = ga.Get<DateTime?>("Chitrio.Upi.BuyerSaysPaid") != null,
            InvoiceNo = ga.Get<string>(GstInvoiceService.InvoiceNoKey),
            InvoiceTitle = s.DocType == GstDocType.TaxInvoice ? "Tax invoice" : "Bill of supply",
            BuyerGstin = ga.Get<string>(GstInvoiceService.BuyerGstinKey) ?? order.VatNumber,
            CourierReady = s.ShiprocketReady,
            Awb = ga.Get<string>(CourierService.AwbKey),
            CourierName = ga.Get<string>(CourierService.CourierKey),
            CourierStatus = ga.Get<string>(CourierService.StatusKey),
            LabelUrl = ga.Get<string>(CourierService.LabelKey),
            Pickup = ga.Get<string>(CourierService.PickupKey),
            Pincode = addr?.ZipPostalCode
        });
    }
}
