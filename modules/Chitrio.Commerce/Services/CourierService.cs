using Chitrio.Commerce.Core;
using Chitrio.Commerce.Settings;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Chitrio.Commerce.Services;

/// <summary>Books an order with the shop's own Shiprocket account and keeps the tracking in sync.</summary>
public class CourierService
{
    public const string ShipmentIdKey = "Chitrio.Courier.ShipmentId";
    public const string AwbKey = "Chitrio.Courier.Awb";
    public const string LabelKey = "Chitrio.Courier.LabelUrl";
    public const string CourierKey = "Chitrio.Courier.Name";
    public const string PickupKey = "Chitrio.Courier.Pickup";
    public const string StatusKey = "Chitrio.Courier.Status";

    private readonly SmartDbContext _db;
    private readonly ISettingFactory _settingFactory;
    private readonly DeliveryService _delivery;
    private readonly IOrderProcessingService _orders;

    public CourierService(SmartDbContext db, ISettingFactory settingFactory, DeliveryService delivery, IOrderProcessingService orders)
    {
        _db = db;
        _settingFactory = settingFactory;
        _delivery = delivery;
        _orders = orders;
    }

    public static bool IsCod(Order o) => o.PaymentMethodSystemName == "Payments.CashOnDelivery" && o.PaymentStatus != PaymentStatus.Paid;

    public static ShiprocketOrder MapOrder(Order order, CommerceSettings s)
    {
        var a = order.ShippingAddress ?? order.BillingAddress;
        return new ShiprocketOrder
        {
            OrderNumber = order.GetOrderNumber(),
            OrderDate = FinancialYear.ToIst(order.CreatedOnUtc),
            PickupLocation = s.ShiprocketPickupLocation.NullEmpty() ?? "Primary",
            FirstName = a?.FirstName.NullEmpty() ?? "Customer",
            LastName = a?.LastName,
            Address1 = a?.Address1,
            Address2 = a?.Address2,
            City = a?.City,
            Pincode = a?.ZipPostalCode,
            State = a?.StateProvince?.Name ?? GstStates.NameFromCode(GstStates.CodeFromAbbr(Pincode.StateAbbrGuess(a?.ZipPostalCode)) ?? ""),
            Email = a?.Email,
            Phone = a?.PhoneNumber,
            Cod = IsCod(order),
            SubTotal = order.OrderTotal,
            WeightKg = Math.Max(0.1m, order.OrderItems.Sum(i => (i.ItemWeight ?? i.Product?.Weight ?? 0) * i.Quantity) is var w && w > 0 ? w : s.DefaultWeightKg),
            Items = order.OrderItems.Select(i => new ShiprocketItem
            {
                Name = i.Product?.Name ?? "Item",
                Sku = i.Sku.NullEmpty() ?? i.Product?.Sku ?? ("P" + i.ProductId),
                Units = i.Quantity,
                UnitPrice = i.UnitPriceInclTax,
                Hsn = i.Product?.CustomsTariffNumber
            }).ToList()
        };
    }

    /// <summary>Create order, assign AWB, schedule pickup, get label. Safe to press again: continues where it stopped.</summary>
    public async Task<string> BookAsync(Order order)
    {
        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        if (!s.ShiprocketReady) throw new ShiprocketException("Add your Shiprocket API user and pickup pincode first (Plugins > Chitrio India > Courier).");
        var api = _delivery.CreateApi(s);
        var ga = order.GenericAttributes;

        var shipmentId = ga.Get<long>(ShipmentIdKey);
        if (shipmentId == 0)
        {
            var (oid, sid) = await api.CreateOrderAsync(MapOrder(order, s));
            shipmentId = sid;
            ga.Set(ShipmentIdKey, sid);
            _db.OrderNotes.Add(order, $"Courier: Shiprocket order {oid} / shipment {sid} created.");
            await _db.SaveChangesAsync();
        }

        var awb = ga.Get<string>(AwbKey);
        if (awb.IsEmpty())
        {
            var (code, courier) = await api.AssignAwbAsync(shipmentId);
            awb = code;
            ga.Set(AwbKey, awb);
            ga.Set(CourierKey, courier);
            _db.OrderNotes.Add(order, $"Courier: AWB {awb} ({courier}).");
            await _db.SaveChangesAsync();

            // Smartstore shipment with tracking number, so the buyer sees tracking in the order and mails.
            var shipment = await _orders.AddShipmentAsync(order, courier, awb, ShiprocketApi.TrackingUrl(awb), null);
            if (shipment != null) await _db.SaveChangesAsync();
        }

        if (ga.Get<string>(PickupKey).IsEmpty())
        {
            try
            {
                var pickup = await api.GeneratePickupAsync(shipmentId);
                ga.Set(PickupKey, pickup.NullEmpty() ?? "requested");
                _db.OrderNotes.Add(order, "Courier: pickup " + (pickup ?? "requested") + ".");
            }
            catch (ShiprocketException ex)
            {
                _db.OrderNotes.Add(order, "Courier: pickup not scheduled yet. " + ex.Message);
            }
        }

        if (ga.Get<string>(LabelKey).IsEmpty())
        {
            try { ga.Set(LabelKey, await api.GenerateLabelAsync(shipmentId)); }
            catch (ShiprocketException ex) { _db.OrderNotes.Add(order, "Courier: label not ready. " + ex.Message); }
        }
        await _db.SaveChangesAsync();
        return awb;
    }

    /// <summary>Pulls the tracking status; marks the shipment shipped / delivered when the courier says so.</summary>
    public async Task<ShiprocketTracking> RefreshAsync(Order order, string statusFromWebhook = null)
    {
        var awb = order.GenericAttributes.Get<string>(AwbKey);
        if (awb.IsEmpty()) return null;

        ShiprocketTracking t;
        if (statusFromWebhook.HasValue())
        {
            t = new ShiprocketTracking { Awb = awb, Status = statusFromWebhook, Delivered = statusFromWebhook.EqualsNoCase("Delivered") };
        }
        else
        {
            var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
            t = await _delivery.CreateApi(s).TrackAsync(awb);
        }

        var old = order.GenericAttributes.Get<string>(StatusKey);
        if (t.Status.HasValue() && !t.Status.EqualsNoCase(old))
        {
            order.GenericAttributes.Set(StatusKey, t.Status);
            _db.OrderNotes.Add(order, "Courier status: " + t.Status);
        }

        var shipments = await _db.Shipments.Where(x => x.OrderId == order.Id && x.TrackingNumber == awb).ToListAsync();
        bool moving = t.Delivered || (t.Status ?? "").ContainsNoCase("transit") || (t.Status ?? "").ContainsNoCase("picked") || (t.Status ?? "").ContainsNoCase("out for delivery");
        foreach (var sh in shipments)
        {
            if (moving && sh.ShippedDateUtc == null) await _orders.ShipAsync(sh, true);
            if (t.Delivered && sh.DeliveryDateUtc == null) await _orders.DeliverAsync(sh, true);
        }
        await _db.SaveChangesAsync();
        return t;
    }
}
