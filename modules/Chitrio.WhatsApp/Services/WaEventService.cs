using System.Net.Http;
using System.Threading;
using Chitrio.WhatsApp.Settings;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Common;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Stores;

namespace Chitrio.WhatsApp.Services;

/// <summary>
/// Reads orders / carts and reports them to Chitrio. Called by the 1-minute task (and the admin "send a test" button).
/// State lives in GenericAttributes, so a retry after a failed call is simply the next run, and nothing is sent twice
/// (Chitrio also dedupes on the order + stage).
/// </summary>
public class WaEventService
{
    private const int Batch = 25;
    private readonly SmartDbContext _db;
    private readonly ChitrioWaClient _client;
    private readonly IStoreContext _storeContext;
    private readonly ILogger<WaEventService> _logger;

    private readonly ChPack _pack;
    private readonly WaCatalogService _catalog;
    private PackGate _gate = PackGate.India;

    /// <summary>Owner alerts in English when the owner picked it, and always where the country pack has no Hindi.</summary>
    private bool OwnerEn(ChitrioWaSettings s) => s.OwnerLanguage is "en" || !_gate.Hindi;
    /// <summary>The shop's own currency for amounts that are not on an order (cart total, COD saving).</summary>
    private string ShopCurrency => _gate.Currency.NullEmpty() ?? _storeContext.CurrentStore?.DefaultCurrency?.CurrencyCode ?? "INR";

    public WaEventService(SmartDbContext db, ChitrioWaClient client, IStoreContext storeContext, ILogger<WaEventService> logger, ChPack pack, WaCatalogService catalog)
    {
        _pack = pack;
        _catalog = catalog;
        _db = db;
        _client = client;
        _storeContext = storeContext;
        _logger = logger;
    }

    /// <param name="Catalog">The catalogue for AI replies in this run: null (off / not due), unchanged, sent, not-on, or "error: ...".</param>
    public sealed record RunResult(int Placed, int Stages, int Carts, List<string> Errors, string Catalog = null);

    /// <summary>The shop's public https address: Url when it is https (SecureUrl can be stale after a domain move).</summary>
    public static string BaseUrl(Store store)
    {
        string url = (store.Url ?? "").Trim();
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && store.SecureUrl.HasValue()) url = store.SecureUrl.Trim();
        return url.TrimEnd('/');
    }

    private object Shop(Store store, ChitrioWaSettings s) => new
    {
        name = store.Name,
        url = BaseUrl(store),
        owner_phone = s.OwnerPhone.NullEmpty(),
        lang = OwnerEn(s) ? "en" : "hi",
    };

    private async Task<string> CultureOfAsync(int languageId) =>
        await _db.Languages.AsNoTracking().Where(l => l.Id == languageId).Select(l => l.LanguageCulture).FirstOrDefaultAsync() ?? "en-US";

    /// <summary>The order event body (the "order" call when <paramref name="stage"/> is null, else "order-status").</summary>
    public async Task<object> OrderBodyAsync(Order o, Store store, ChitrioWaSettings s, string stage, bool buyerOptIn, bool notifyOwner)
    {
        string buyerLang = WaStage.Lang(await CultureOfAsync(o.CustomerLanguageId));
        bool ownerHi = !OwnerEn(s);
        var addr = o.ShippingAddress ?? o.BillingAddress;
        var items = WaStage.Items(o.OrderItems.Select(i => (i.Product?.Name ?? "", i.Quantity)), 100, ownerHi);
        var ship = o.Shipments.OrderByDescending(x => x.CreatedOnUtc).FirstOrDefault();
        string baseUrl = BaseUrl(store);
        var now = DateTime.UtcNow;
        var links = new Dictionary<string, string>
        {
            ["view"] = WaLinks.Build(baseUrl, s.LinkSecret, WaLinks.Track, o.Id, WaLinks.TrackTtl, now),
        };
        if (stage == null)
        {
            links["accept"] = WaLinks.Build(baseUrl, s.LinkSecret, WaLinks.Owner, o.Id, WaLinks.OwnerTtl, now, WaStage.StepAccept);
            links["open"] = WaLinks.Build(baseUrl, s.LinkSecret, WaLinks.Owner, o.Id, WaLinks.OwnerTtl, now);
        }
        return new
        {
            shop = Shop(store, s),
            order = new
            {
                @ref = o.Id.ToString(),
                number = o.GetOrderNumber(),
                total = WaStage.Money(o.OrderTotal * (o.CurrencyRate > 0 ? o.CurrencyRate : 1), o.CustomerCurrencyCode),
                items,
                payment = WaStage.PaymentLabel(o.PaymentMethodSystemName, o.PaymentStatus, ownerHi),
            },
            buyer = new
            {
                name = addr?.FirstName ?? o.BillingAddress?.FirstName,
                phone = (o.BillingAddress?.PhoneNumber).NullEmpty() ?? o.ShippingAddress?.PhoneNumber,
                city = addr?.City,
                opted_in = buyerOptIn,
                lang = buyerLang,
            },
            stage,
            courier = stage == WaStage.Shipped ? (ship?.GenericAttributes.Get<string>("ChitrioShip.Carrier")).NullEmpty() : null,
            tracking = stage == WaStage.Shipped ? ship?.TrackingNumber.NullEmpty() : null,
            links,
            notify_owner = notifyOwner,
        };
    }

    private IQueryable<Order> Orders(int storeId) => _db.Orders
        .Include(x => x.OrderItems).ThenInclude(x => x.Product)
        .Include(x => x.BillingAddress).Include(x => x.ShippingAddress).Include(x => x.Shipments)
        .Where(x => !x.Deleted && (storeId == 0 || x.StoreId == storeId));

    private async Task<HashSet<int>> OrderIdsWithAsync(string key, IEnumerable<int> ids) =>
        (await _db.GenericAttributes.AsNoTracking().Where(g => g.KeyGroup == nameof(Order) && g.Key == key && ids.Contains(g.EntityId))
            .Select(g => g.EntityId).ToListAsync()).ToHashSet();

    private async Task<bool> CustomerOptedInAsync(int customerId)
    {
        var v = await _db.GenericAttributes.AsNoTracking()
            .Where(g => g.KeyGroup == nameof(Customer) && g.EntityId == customerId && g.Key == WaStage.GaCustomerOptIn)
            .Select(g => g.Value).FirstOrDefaultAsync();
        return v.HasValue();
    }

    /// <param name="catalogNow">Look at the catalogue for AI replies now (admin "Check now"), not only every few minutes.</param>
    public async Task<RunResult> RunAsync(ChitrioWaSettings s, CancellationToken ct, bool catalogNow = false)
    {
        var errors = new List<string>();
        int placed = 0, stages = 0, carts = 0;
        if (!s.Enabled || !s.LinkSecret.HasValue()) return new RunResult(0, 0, 0, errors);
        // Country gate. US / Canada: no WhatsApp at all (alerts go by email), nothing is reported. UAE and India: on.
        _gate = await _pack.GetAsync();
        if (!_gate.WhatsAppOrder && !_gate.WhatsAppOptIn) return new RunResult(0, 0, 0, errors);
        bool buyerOk = _gate.WhatsAppOptIn;
        var store = _storeContext.CurrentStore;
        var now = DateTime.UtcNow;
        var since = s.ActiveSinceUtc ?? now;

        // 1. New orders: owner alert + buyer confirmation.
        var fresh = await Orders(store.Id).Where(o => o.CreatedOnUtc >= since && o.CreatedOnUtc >= now.AddDays(-2))
            .OrderBy(o => o.Id).Take(200).Select(o => o.Id).ToListAsync(ct);
        var done = await OrderIdsWithAsync(WaStage.GaPlacedSent, fresh);
        foreach (var id in fresh.Where(i => !done.Contains(i)).Take(Batch))
        {
            var o = await Orders(store.Id).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (o == null) continue;
            bool optIn = buyerOk && s.BuyerUpdates && await CustomerOptedInAsync(o.CustomerId);
            var r = await _client.SendAsync(s, store.Id, HttpMethod.Post, "order", await OrderBodyAsync(o, store, s, null, optIn, s.OwnerAlerts && _gate.WhatsAppOrder), ct);
            if (!r.Ok) { errors.Add($"order {id}: {r.Error}"); if (r.Status is 0 or >= 500 or 429) break; continue; }
            o.GenericAttributes.Set(WaStage.GaPlacedSent, now.ToString("o"));
            o.GenericAttributes.Set(WaStage.GaBuyerOptIn, optIn);
            // No WhatsApp number of the shop's own yet: no paid message was sent. The admin order page gets a free one-tap
            // link to confirm the order to the buyer on WhatsApp from the owner's phone (the store's order email still goes).
            if (r.OwnerFallbackLink is { } wa)
                _db.OrderNotes.Add(o, "WhatsApp: confirm this order to the buyer for free (opens WhatsApp on your phone): " + wa, false);
            o.GenericAttributes.Set(WaStage.GaStageSent, WaStage.Placed);
            await _db.SaveChangesAsync(ct);
            placed++;
        }

        // 2. Buyer updates: shipped / delivered / cancelled, forward only, opted-in buyers only.
        if (s.BuyerUpdates && buyerOk)
        {
            var optedOrders = await _db.GenericAttributes.AsNoTracking()
                .Where(g => g.KeyGroup == nameof(Order) && g.Key == WaStage.GaBuyerOptIn && g.Value == "True")
                .Select(g => g.EntityId).ToListAsync(ct);
            var recent = await Orders(store.Id).Where(o => optedOrders.Contains(o.Id) && o.UpdatedOnUtc >= now.AddDays(-3))
                .OrderBy(o => o.UpdatedOnUtc).Take(200).ToListAsync(ct);
            foreach (var o in recent)
            {
                if (stages >= Batch) break;
                string last = o.GenericAttributes.Get<string>(WaStage.GaStageSent);
                string send = WaStage.ToSend(WaStage.Of(o.OrderStatus, o.ShippingStatus), last);
                if (send == null) continue;
                var r = await _client.SendAsync(s, store.Id, HttpMethod.Post, "order-status", await OrderBodyAsync(o, store, s, send, true, false), ct);
                if (!r.Ok) { errors.Add($"order {o.Id} {send}: {r.Error}"); if (r.Status is 0 or >= 500 or 429) break; continue; }
                o.GenericAttributes.Set(WaStage.GaStageSent, send);
                await _db.SaveChangesAsync(ct);
                stages++;
            }
        }

        // 3. Carts left behind: step 1 after CartFirstHours, step 2 after CartSecondHours. Opted-in buyers with a number only.
        if (s.CartReminder && buyerOk)
        {
            int h1 = Math.Clamp(s.CartFirstHours, 1, 12), h2 = Math.Clamp(s.CartSecondHours, h1 + 1, 72);
            var lines = await _db.ShoppingCartItems.AsNoTracking()
                .Where(c => c.ShoppingCartTypeId == (int)ShoppingCartType.ShoppingCart && c.StoreId == store.Id && c.UpdatedOnUtc >= now.AddHours(-(h2 + 48)))
                .GroupBy(c => c.CustomerId).Select(g => new { CustomerId = g.Key, Last = g.Max(x => x.UpdatedOnUtc) })
                .Where(x => x.Last <= now.AddHours(-h1)).Take(200).ToListAsync(ct);
            var ids = lines.Select(l => l.CustomerId).ToList();
            var opted = (await _db.GenericAttributes.AsNoTracking()
                .Where(g => g.KeyGroup == nameof(Customer) && g.Key == WaStage.GaCustomerOptIn && ids.Contains(g.EntityId))
                .Select(g => g.EntityId).ToListAsync(ct)).ToHashSet();
            foreach (var l in lines.Where(l => opted.Contains(l.CustomerId)))
            {
                if (carts >= Batch) break;
                int step = l.Last <= now.AddHours(-h2) ? 2 : 1;
                if (step == 2 && l.Last < now.AddHours(-(h2 + 48))) continue;
                var c = await _db.Customers.Include(x => x.BillingAddress).FirstOrDefaultAsync(x => x.Id == l.CustomerId, ct);
                if (c == null || c.Deleted || !c.Active) continue;
                string stamp = l.Last.Ticks.ToString();
                string sent = c.GenericAttributes.Get<string>(WaStage.GaCustomerCart) ?? "";
                // "<stamp>:<step>": new cart activity makes a new stamp, so the steps start over.
                int sentStep = sent.StartsWith(stamp + ":") && int.TryParse(sent[(stamp.Length + 1)..], out var ss) ? ss : 0;
                if (sentStep >= step) continue;
                if (step == 2 && sentStep == 0 && l.Last < now.AddHours(-(h2 + 6))) continue;   // missed the window: never a late first message
                if (await _db.Orders.AnyAsync(o => o.CustomerId == c.Id && o.CreatedOnUtc >= l.Last, ct)) continue;
                string phone = c.GenericAttributes.Get<string>(WaStage.GaCustomerPhone).NullEmpty() ?? c.BillingAddress?.PhoneNumber;
                if (!phone.HasValue()) continue;
                var items = await _db.ShoppingCartItems.AsNoTracking().Include(x => x.Product)
                    .Where(x => x.CustomerId == c.Id && x.ShoppingCartTypeId == (int)ShoppingCartType.ShoppingCart && x.StoreId == store.Id && x.ParentItemId == null)
                    .ToListAsync(ct);
                if (items.Count == 0) continue;
                string lang = c.GenericAttributes.LanguageId is int li && li > 0 ? WaStage.Lang(await CultureOfAsync(li)) : null;
                decimal total = items.Sum(i => (i.Product?.Price ?? 0) * i.Quantity);
                var body = new
                {
                    shop = Shop(store, s),
                    buyer = new { name = c.BillingAddress?.FirstName ?? c.FirstName, phone, opted_in = true, lang },
                    @ref = $"{c.Id}:{stamp}",
                    items = WaStage.Items(items.Select(i => (i.Product?.Name ?? "", i.Quantity)), 80, (lang ?? (OwnerEn(s) ? "en" : "hi")) == "hi"),
                    total = WaStage.Money(total, ShopCurrency),
                    step,
                    coupon = step == 2 ? s.CartCoupon.NullEmpty() : null,
                    link = WaLinks.Build(BaseUrl(store), s.LinkSecret, WaLinks.Cart, c.Id, WaLinks.CartTtl, now),
                };
                var r = await _client.SendAsync(s, store.Id, HttpMethod.Post, "cart-nudge", body, ct);
                if (!r.Ok) { errors.Add($"cart {c.Id}: {r.Error}"); if (r.Status is 0 or >= 500 or 429) break; continue; }
                if (r.RetryLater) continue;
                c.GenericAttributes.Set(WaStage.GaCustomerCart, stamp + ":" + step);
                await _db.SaveChangesAsync(ct);
                carts++;
            }
        }

        // 4. COD shield: risky COD buyers confirm on the shop's own WhatsApp (and get one reminder when the shop reminds).
        if (s.CodConfirmMessages && buyerOk && _gate.CodShield) await CodAsksAsync(s, store, now, errors, ct);

        // 5. AI replies: the shop's catalogue and facts, when the owner switched it on (sent on change, or every 6 hours).
        //    Country gate as above: this line is never reached where the country pack has WhatsApp off.
        string catalog = s.AiReplies ? await _catalog.PushIfDueAsync(s, store, _gate, catalogNow, ct) : null;
        if (catalog != null && catalog.StartsWith("error", StringComparison.Ordinal)) errors.Add("catalog: " + catalog);

        if (errors.Count > 0) _logger.LogWarning("Chitrio WhatsApp: {Count} event(s) not reported: {First}", errors.Count, errors[0]);
        return new RunResult(placed, stages, carts, errors, catalog);
    }

    public const string GaCodAsk = "ChitrioWa.CodAskSent", GaCodRemind = "ChitrioWa.CodRemindSent", GaCodDry = "ChitrioWa.CodAskDryRun";

    /// <summary>
    /// One message per risky COD order (confirm / prepaid offer / advance), plus one reminder after the shop's
    /// "no answer" time. Opted-in buyers only. Dry run (default until the templates are approved): the message is written
    /// to the order notes and nothing leaves the shop.
    /// </summary>
    private async Task CodAsksAsync(ChitrioWaSettings s, Store store, DateTime now, List<string> errors, CancellationToken ct)
    {
        var waiting = await _db.GenericAttributes.AsNoTracking()
            .Where(g => g.KeyGroup == nameof(Order) && g.Key == WaCod.StateKey && g.Value == "awaiting")
            .Select(g => g.EntityId).OrderByDescending(x => x).Take(100).ToListAsync(ct);
        if (waiting.Count == 0) return;
        var asked = await OrderIdsWithAsync(GaCodAsk, waiting);
        var reminded = await OrderIdsWithAsync(GaCodRemind, waiting);
        var remindDue = await OrderIdsWithAsync(WaCod.RemindKey, waiting);
        int n = 0;
        foreach (var id in waiting)
        {
            if (n >= Batch) break;
            string kind;
            if (!asked.Contains(id)) kind = null;               // first message: kind from the shop's action
            else if (remindDue.Contains(id) && !reminded.Contains(id)) kind = "reminder";
            else continue;
            var o = await Orders(store.Id).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (o == null || o.OrderStatus == OrderStatus.Cancelled || o.CreatedOnUtc < now.AddDays(-4)) continue;
            var ga = o.GenericAttributes;
            var action = ga.Get<string>(WaCod.ActionKey);
            if (!action.HasValue() || action == "none") continue;
            kind ??= action is "prepaid" or "advance" ? action : "confirm";
            var link = ga.Get<string>(WaCod.LinkKey);
            if (!link.HasValue()) continue;

            string lang = WaStage.Lang(await CultureOfAsync(o.CustomerLanguageId));
            bool optIn = await CustomerOptedInAsync(o.CustomerId);
            var addr = o.BillingAddress ?? o.ShippingAddress;
            string total = WaStage.Money(o.OrderTotal * (o.CurrencyRate > 0 ? o.CurrencyRate : 1), o.CustomerCurrencyCode);
            decimal amt = kind == "prepaid" ? ga.Get<decimal>(WaCod.PrepaidOffKey) : kind == "advance" ? ga.Get<decimal>(WaCod.AdvanceKey) : 0;
            string amount = amt > 0 ? WaStage.Money(amt, ShopCurrency) : null;
            var links = new Dictionary<string, string>
            {
                ["confirm"] = link + "&a=yes",
                ["cancel"] = link + "&a=no",
            };
            if (kind is "prepaid" or "advance") links["pay"] = link;
            // The buyer may also answer by replying 1 / 2 on WhatsApp: Chitrio posts that answer to this address of the shop.
            if (Core.WaCodMessage.AnswerLink(link) is { } answerLink) links["answer"] = answerLink;
            var (template, text, buttons) = WaCod.Render(kind, lang == "hi", addr?.FirstName, o.GetOrderNumber(), total, store.Name, amount);

            if (s.CodConfirmDryRun || !optIn)
            {
                // Test mode, or the buyer did not tick WhatsApp updates: nothing is sent. The owner can still use "Ask on WhatsApp".
                string why = !optIn ? "buyer did not opt in to WhatsApp, not sent" : "test mode, not sent";
                var btn = Core.WaCodMessage.ButtonsNote(kind, buttons, link, links["confirm"], links["cancel"]);
                _db.OrderNotes.Add(o, $"WhatsApp COD {kind} ({why}): template {template} ({lang}) to {Mask(addr?.PhoneNumber, _gate.Dial)}: " + text + " " + btn, false);
                ga.Set(GaCodDry, $"{template}|{lang}|{(optIn ? "opted-in" : "no-opt-in")}");
            }
            else
            {
                var body = new
                {
                    shop = Shop(store, s),
                    order = new { @ref = o.Id.ToString(), number = o.GetOrderNumber(), total },
                    buyer = new { name = addr?.FirstName, phone = (o.BillingAddress?.PhoneNumber).NullEmpty() ?? o.ShippingAddress?.PhoneNumber, opted_in = true, lang },
                    kind,
                    amount,
                    links,
                };
                var r = await _client.SendAsync(s, store.Id, HttpMethod.Post, "cod-confirm", body, ct);
                if (!r.Ok) { errors.Add($"cod {id} {kind}: {r.Error}"); if (r.Status is 0 or >= 500 or 429) break; continue; }
            }
            ga.Set(kind == "reminder" ? GaCodRemind : GaCodAsk, now.ToString("o"));
            await _db.SaveChangesAsync(ct);
            n++;
        }
    }

    private static string Mask(string phone, string dial = "+91")
    {
        var d = new string((phone ?? "").Where(char.IsDigit).ToArray());
        return d.Length >= 4 ? (dial.NullEmpty() ?? "+") + " ••••• " + d[^4..] : "(no number)";
    }
}
