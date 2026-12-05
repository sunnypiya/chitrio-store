using System.Threading;
using Chitrio.Commerce.Core;
using Chitrio.Commerce.Filters;
using Chitrio.Commerce.Providers;
using Chitrio.Commerce.Settings;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;

namespace Chitrio.Commerce.Services;

/// <summary>
/// COD shield: scores a COD order (or a cart at checkout) from THIS shop's own history, stores the result on the order
/// and runs the shop's chosen action. All state lives in Order GenericAttributes (keys below), so other modules
/// (Easy owner app, WhatsApp) read it without a code reference.
/// </summary>
public class CodShieldService
{
    // Order GenericAttributes (KeyGroup "Order")
    public const string RiskKey = "Chitrio.Cod.Risk";            // low | medium | high
    public const string ScoreKey = "Chitrio.Cod.RiskScore";
    public const string WhyKey = "Chitrio.Cod.RiskWhy";          // JSON [[key,points,en,hi],...]
    public const string ActionKey = "Chitrio.Cod.Action";        // none | confirm | prepaid | advance
    public const string DueKey = "Chitrio.Cod.DueUtc";
    public const string RemindKey = "Chitrio.Cod.RemindedUtc";
    public const string PrepaidOffKey = "Chitrio.Cod.PrepaidOff";
    public const string AdvanceKey = "Chitrio.Cod.AdvanceDue";
    public const string AdvancePaidKey = "Chitrio.Cod.AdvancePaid";
    public const string AdvanceUtrKey = "Chitrio.Cod.AdvanceUtr";
    public const string OutcomeKey = "Chitrio.Cod.Outcome";      // delivered | rto
    public const string DecidedKey = "Chitrio.Cod.DecidedUtc";   // when the risky order got confirmed / stopped
    // States (Events.CodStateKey): awaiting | confirmed | declined | expired | prepay | advance-check
    public const string RazorpaySystemName = "Payments.Razorpay";
    /// <summary>HttpContext.Items key the one-page checkout fills with what the buyer typed (phone, pincode, address).</summary>
    public const string ProbeItemKey = "Chitrio.Checkout.Probe";
    public const string BlockedItemKey = "Chitrio.Cod.Blocked";

    private readonly SmartDbContext _db;
    private readonly DeliveryService _delivery;
    private readonly ISettingService _settingService;
    private readonly ILogger<CodShieldService> _logger;

    public CodShieldService(SmartDbContext db, DeliveryService delivery, ISettingService settingService, ILogger<CodShieldService> logger)
    {
        _db = db;
        _delivery = delivery;
        _settingService = settingService;
        _logger = logger;
    }

    // ------------------------------------------------------------------ scoring

    public async Task<CodRiskInput> GatherAsync(int storeId, CommerceSettings s, string phone, string shipPhone, string address1, string address2,
        string city, string pin, decimal total, int maxQty, DateTime whenUtc, int excludeOrderId = 0)
    {
        var i = new CodRiskInput
        {
            OrderTotal = total, Phone = phone, ShippingPhone = shipPhone, Address1 = address1, Address2 = address2, City = city,
            Pincode = Pincode.IsValid(pin) ? Pincode.Normalize(pin) : null, MaxQtyOneItem = maxQty,
            HourIst = whenUtc.AddMinutes(330).Hour,
        };
        var orders = _db.Orders.AsNoTracking().Where(o => !o.Deleted && o.Id != excludeOrderId && (storeId == 0 || o.StoreId == storeId));

        var p10 = CodRisk.Phone10(phone);
        if (p10 != null)
        {
            var hist = await orders.Where(o => o.BillingAddress.PhoneNumber.EndsWith(p10))
                .Select(o => new { o.Id, o.OrderStatusId, o.ShippingStatusId, o.CreatedOnUtc }).Take(200).ToListAsync();
            var ids = hist.Select(h => h.Id).ToList();
            var ga = await _db.GenericAttributes.AsNoTracking()
                .Where(g => g.KeyGroup == "Order" && ids.Contains(g.EntityId) && (g.Key == OutcomeKey || g.Key == Events.CodStateKey))
                .Select(g => new { g.EntityId, g.Key, g.Value }).ToListAsync();
            var rto = ga.Where(g => g.Key == OutcomeKey && g.Value == "rto").Select(g => g.EntityId).ToHashSet();
            var refused = ga.Where(g => g.Key == Events.CodStateKey && (g.Value == "declined" || g.Value == "expired")).Select(g => g.EntityId).ToHashSet();
            i.OrdersBefore = hist.Count;
            i.RtoBefore = rto.Count;
            i.DeliveredBefore = hist.Count(h => !rto.Contains(h.Id)
                && (h.ShippingStatusId == (int)ShippingStatus.Delivered || h.OrderStatusId == (int)OrderStatus.Complete));
            i.CancelledBefore = hist.Count(h => !rto.Contains(h.Id) && (h.OrderStatusId == (int)OrderStatus.Cancelled || refused.Contains(h.Id)));
            i.SamePhoneLast24h = hist.Count(h => h.CreatedOnUtc >= whenUtc.AddHours(-24) && h.OrderStatusId != (int)OrderStatus.Cancelled);
        }

        if (i.Pincode != null)
        {
            var pinOrders = await orders.Where(o => o.ShippingAddress.ZipPostalCode == i.Pincode
                    && (o.ShippingStatusId == (int)ShippingStatus.Shipped || o.ShippingStatusId == (int)ShippingStatus.Delivered || o.OrderStatusId == (int)OrderStatus.Cancelled))
                .Select(o => new { o.Id, o.ShippingStatusId, o.OrderStatusId }).Take(500).ToListAsync();
            var pinIds = pinOrders.Select(x => x.Id).ToList();
            var pinRto = (await _db.GenericAttributes.AsNoTracking()
                .Where(g => g.KeyGroup == "Order" && g.Key == OutcomeKey && g.Value == "rto" && pinIds.Contains(g.EntityId))
                .Select(g => g.EntityId).ToListAsync()).ToHashSet();
            i.PincodeRto = pinRto.Count;
            i.PincodeShipped = pinOrders.Count(x => pinRto.Contains(x.Id) || x.ShippingStatusId == (int)ShippingStatus.Shipped || x.ShippingStatusId == (int)ShippingStatus.Delivered);
            try
            {
                var q = await _delivery.QuoteAsync(s, storeId, i.Pincode, 0, total);
                if (q.Valid) i.PincodeServiceable = q.Serviceable && q.Cod;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "COD shield: pincode check failed for {Pin}", i.Pincode);
            }
        }

        var recent = await orders.Where(o => o.OrderStatusId != (int)OrderStatus.Cancelled)
            .OrderByDescending(o => o.Id).Take(200).Select(o => o.OrderTotal).ToListAsync();
        i.ShopOrders = recent.Count;
        i.ShopAverage = recent.Count > 0 ? recent.Average() : 0;
        return i;
    }

    public async Task<CodRiskResult> ScoreOrderAsync(Order o, CommerceSettings s)
    {
        var bill = o.BillingAddress ?? await _db.Addresses.FindAsync(o.BillingAddressId);
        var ship = o.ShippingAddress ?? (o.ShippingAddressId is int sid ? await _db.Addresses.FindAsync(sid) : null) ?? bill;
        int maxQty = o.OrderItems != null && o.OrderItems.Any() ? o.OrderItems.Max(x => x.Quantity)
            : await _db.OrderItems.Where(x => x.OrderId == o.Id).Select(x => (int?)x.Quantity).MaxAsync() ?? 0;
        var input = await GatherAsync(o.StoreId, s, bill?.PhoneNumber, ship?.PhoneNumber, ship?.Address1, ship?.Address2, ship?.City, ship?.ZipPostalCode,
            o.OrderTotal, maxQty, o.CreatedOnUtc == default ? DateTime.UtcNow : o.CreatedOnUtc, o.Id);
        return CodRisk.Score(input, s.CodShieldMediumAt, s.CodShieldHighAt);
    }

    /// <summary>Checkout-time score (before the order exists). Probe = what the buyer typed on the one-page checkout.</summary>
    public async Task<CodRiskResult> ScoreCartAsync(ShoppingCart cart, CommerceSettings s, decimal total, IDictionary<string, string> probe)
    {
        var c = cart.Customer;
        string P(string k) => probe != null && probe.TryGetValue(k, out var v) ? v : null;
        var a = c?.ShippingAddress ?? c?.BillingAddress;
        string phone = P("phone") ?? c?.BillingAddress?.PhoneNumber;
        if (CodRisk.Phone10(phone) == null) return null;   // nothing typed yet: never judge an empty form
        int maxQty = cart.Items.Length > 0 ? cart.Items.Max(x => x.Item.Quantity) : 0;
        var input = await GatherAsync(cart.StoreId, s, phone, P("phone") ?? a?.PhoneNumber, P("address1") ?? a?.Address1, P("address2") ?? a?.Address2,
            P("city") ?? a?.City, P("pincode") ?? a?.ZipPostalCode, total, maxQty, DateTime.UtcNow);
        return CodRisk.Score(input, s.CodShieldMediumAt, s.CodShieldHighAt);
    }

    // ------------------------------------------------------------------ actions at placement

    public async Task<bool> RazorpayReadyAsync(int storeId)
    {
        var key = await _settingService.GetSettingByKeyAsync<string>("RazorpaySettings.KeyId", null, storeId, true);
        var secret = await _settingService.GetSettingByKeyAsync<string>("RazorpaySettings.KeySecret", null, storeId, true);
        if (!key.HasValue() || !secret.HasValue()) return false;
        var active = await _settingService.GetSettingByKeyAsync<string>("PaymentSettings.ActivePaymentMethodSystemNames", null, storeId, true);
        return (active ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(RazorpaySystemName);
    }

    /// <summary>Online pay route for a prepaid switch / advance: the shop's Razorpay, else the shop's UPI QR, else null.</summary>
    public async Task<string> OnlineRouteAsync(CommerceSettings s, int storeId)
        => await RazorpayReadyAsync(storeId) ? "razorpay" : s.UpiReady ? "upi" : null;

    /// <summary>Scores a just-placed COD order and starts the shop's action. Returns the level.</summary>
    public async Task<string> ApplyAtPlacementAsync(Order order, CommerceSettings s, string confirmUrl, string token)
    {
        var r = await ScoreOrderAsync(order, s);
        var ga = order.GenericAttributes;
        var action = CodRisk.Action(r.Level, s.CodShieldMediumAction, s.CodShieldHighAction);
        string route = action is CodRisk.ActPrepaid or CodRisk.ActAdvance or CodRisk.ActBlock ? await OnlineRouteAsync(s, order.StoreId) : null;
        string why = string.Join("; ", r.Reasons.Where(x => x.Points != 0).Select(x => x.En + $" ({(x.Points > 0 ? "+" : "")}{x.Points})"));

        // A "block" order can still arrive (old checkout page, or the cart changed after the check): ask for online pay instead.
        if (action == CodRisk.ActBlock) action = route != null ? CodRisk.ActPrepaid : CodRisk.ActConfirm;
        if (action is CodRisk.ActPrepaid or CodRisk.ActAdvance && route == null) action = CodRisk.ActConfirm;

        ga.Set(RiskKey, r.Level);
        ga.Set(ScoreKey, r.Score);
        ga.Set(WhyKey, CodRisk.ReasonsJson(r.Reasons));
        ga.Set(ActionKey, action);

        if (action == CodRisk.ActNone)
        {
            _db.OrderNotes.Add(order, $"COD shield: {r.Level.ToUpperInvariant()} risk (score {r.Score}). {why}".Trim(), false);
            return r.Level;
        }

        var due = DateTime.UtcNow.AddHours(Math.Clamp(s.CodShieldConfirmHours, 1, 72));
        ga.Set(Events.CodStateKey, "awaiting");
        ga.Set(Events.CodTokenKey, token);
        ga.Set(Events.CodConfirmUrlKey, confirmUrl);
        ga.Set(DueKey, due.ToString("o"));
        string what = action switch
        {
            CodRisk.ActPrepaid => "buyer is offered online payment with a saving of " + Core.Money.Inr(SetPrepaidOff(order, s)) + ", or confirms COD",
            CodRisk.ActAdvance => "buyer pays an advance of " + Core.Money.Inr(SetAdvance(order, s)) + " online, rest at delivery",
            _ => "buyer confirms on WhatsApp / link",
        };
        _db.OrderNotes.Add(order, $"COD shield: {r.Level.ToUpperInvariant()} risk (score {r.Score}). {why}. Action: {what}, before {due.AddMinutes(330):d MMM HH:mm} IST.", false);
        return r.Level;
    }

    decimal SetPrepaidOff(Order o, CommerceSettings s)
    {
        var off = CodRisk.PrepaidDiscount(o.OrderTotal - o.PaymentMethodAdditionalFeeInclTax, s.CodShieldPrepaidPercent, s.CodShieldPrepaidMax);
        o.GenericAttributes.Set(PrepaidOffKey, off);
        return off;
    }

    decimal SetAdvance(Order o, CommerceSettings s)
    {
        var adv = CodRisk.Advance(o.OrderTotal, s.CodShieldAdvance);
        o.GenericAttributes.Set(AdvanceKey, adv);
        return adv;
    }

    // ------------------------------------------------------------------ buyer answers

    /// <summary>Buyer switches a risky COD order to online payment: the saving and the COD fee come off, payment goes to the shop's own account.</summary>
    public async Task<string> SwitchToPrepaidAsync(Order o, CommerceSettings s)
    {
        var route = await OnlineRouteAsync(s, o.StoreId);
        if (route == null || o.PaymentMethodSystemName != PaymentRulesFilter.CodSystemName) return null;
        var off = o.GenericAttributes.Get<decimal>(PrepaidOffKey);
        var fee = o.PaymentMethodAdditionalFeeInclTax;
        o.OrderDiscount += off;
        o.OrderTotal = Math.Max(1, o.OrderTotal - off - fee);
        o.PaymentMethodAdditionalFeeInclTax = 0;
        o.PaymentMethodAdditionalFeeExclTax = 0;
        o.PaymentMethodSystemName = route == "razorpay" ? RazorpaySystemName : UpiQrProvider.SystemName;
        o.AuthorizationTransactionCode = null;
        o.GenericAttributes.Set(Events.CodStateKey, "prepay");
        o.GenericAttributes.Set(DecidedKey, DateTime.UtcNow.ToString("o"));
        _db.OrderNotes.Add(o, $"COD shield: buyer chose to pay online ({(route == "razorpay" ? "Razorpay" : "UPI QR")}). Saving {Core.Money.Inr(off)}"
            + (fee > 0 ? $" and COD fee {Core.Money.Inr(fee)} removed" : "") + $". New total {Core.Money.Inr(o.OrderTotal)}, waiting for payment.", false);
        await _db.SaveChangesAsync();
        return route;
    }

    // ------------------------------------------------------------------ owner actions + outcomes

    public async Task<bool> OwnerActAsync(Order o, string act, string who, IOrderProcessingService orders)
    {
        var ga = o.GenericAttributes;
        switch (act)
        {
            case "confirm":   // owner called the buyer
                ga.Set(Events.CodStateKey, "confirmed");
                ga.Set(DecidedKey, DateTime.UtcNow.ToString("o"));
                _db.OrderNotes.Add(o, $"COD shield: owner confirmed with the buyer ({who}).", false);
                break;
            case "advance-ok":
                ga.Set(Events.CodStateKey, "confirmed");
                ga.Set(AdvancePaidKey, ga.Get<decimal>(AdvanceKey));
                ga.Set(DecidedKey, DateTime.UtcNow.ToString("o"));
                _db.OrderNotes.Add(o, $"COD shield: owner checked the advance of {Core.Money.Inr(ga.Get<decimal>(AdvanceKey))} in the UPI app ({who}). Collect {Core.Money.Inr(o.OrderTotal - ga.Get<decimal>(AdvanceKey))} at delivery.", false);
                break;
            case "cancel":
                if (o.OrderStatus == OrderStatus.Cancelled) return false;
                ga.Set(Events.CodStateKey, "declined");
                ga.Set(DecidedKey, DateTime.UtcNow.ToString("o"));
                await _db.SaveChangesAsync();
                await orders.CancelOrderAsync(o, true);
                _db.OrderNotes.Add(o, $"COD shield: risky COD order cancelled by the owner ({who}).", false);
                break;
            case "rto":     // parcel came back: feeds this shop's own history
                ga.Set(OutcomeKey, "rto");
                _db.OrderNotes.Add(o, $"COD shield: marked as returned to origin (RTO) by {who}. Future orders from this number and pincode score higher.", false);
                if (o.OrderStatus != OrderStatus.Cancelled)
                {
                    await _db.SaveChangesAsync();
                    await orders.CancelOrderAsync(o, false);
                }
                break;
            default:
                return false;
        }
        await _db.SaveChangesAsync();
        return true;
    }

    /// <summary>Buyers who did not answer in time: remind once (owner decides) or cancel, as the shop chose.</summary>
    public async Task<int> RunDueAsync(int storeId, CommerceSettings s, IOrderProcessingService orders, CancellationToken ct)
    {
        if (!s.CodShieldEnabled) return 0;
        var now = DateTime.UtcNow;
        var awaiting = await _db.GenericAttributes.AsNoTracking()
            .Where(g => g.KeyGroup == "Order" && g.Key == Events.CodStateKey && g.Value == "awaiting")
            .Select(g => g.EntityId).Take(500).ToListAsync(ct);
        int n = 0;
        foreach (var id in awaiting)
        {
            var o = await _db.Orders.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted && (storeId == 0 || x.StoreId == storeId), ct);
            if (o == null || o.OrderStatus == OrderStatus.Cancelled) continue;
            var ga = o.GenericAttributes;
            if (!DateTime.TryParse(ga.Get<string>(DueKey), null, System.Globalization.DateTimeStyles.RoundtripKind, out var due) || due > now) continue;
            if (s.CodShieldNoReply == "cancel" && o.OrderStatus == OrderStatus.Pending)
            {
                ga.Set(Events.CodStateKey, "expired");
                ga.Set(DecidedKey, now.ToString("o"));
                await _db.SaveChangesAsync(ct);
                await orders.CancelOrderAsync(o, true);
                _db.OrderNotes.Add(o, "COD shield: no answer from the buyer in time, order cancelled automatically.", false);
            }
            else if (ga.Get<string>(RemindKey) == null)
            {
                ga.Set(RemindKey, now.ToString("o"));
                ga.Set(DueKey, now.AddHours(Math.Clamp(s.CodShieldConfirmHours, 1, 72)).ToString("o"));
                _db.OrderNotes.Add(o, "COD shield: no answer yet, buyer reminded once. Call the buyer if there is still no answer.", false);
            }
            else continue;
            await _db.SaveChangesAsync(ct);
            n++;
        }
        return n;
    }

    /// <summary>"COD saved" for a period: risky orders the buyer confirmed (or paid for) and risky orders stopped before dispatch.</summary>
    public static async Task<(int Confirmed, int Stopped)> SavedAsync(SmartDbContext db, DateTime fromUtc)
    {
        var decided = await db.GenericAttributes.AsNoTracking()
            .Where(g => g.KeyGroup == "Order" && g.Key == DecidedKey).Select(g => new { g.EntityId, g.Value }).ToListAsync();
        var ids = decided.Where(d => DateTime.TryParse(d.Value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) && t >= fromUtc)
            .Select(d => d.EntityId).ToList();
        if (ids.Count == 0) return (0, 0);
        var states = await db.GenericAttributes.AsNoTracking()
            .Where(g => g.KeyGroup == "Order" && g.Key == Events.CodStateKey && ids.Contains(g.EntityId)).Select(g => g.Value).ToListAsync();
        return (states.Count(v => v is "confirmed" or "prepay"), states.Count(v => v is "declined" or "expired"));
    }
}
