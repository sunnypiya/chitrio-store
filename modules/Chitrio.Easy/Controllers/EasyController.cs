using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chitrio.Easy.Models;
using Chitrio.Easy.Services;
using Chitrio.Easy.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Categories;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Common.Configuration;
using Smartstore.Core.Configuration;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Localization;
using Smartstore.Core.Messaging;
using Smartstore.Core.Security;
using Smartstore.Core.Seo;
using Smartstore.Web.Controllers;

namespace Chitrio.Easy.Controllers;

/// <summary>
/// The owner app at /easy. Phone-first pages with their own small layout (no admin chrome), plain HTML forms
/// so it works on cheap phones and slow networks. Only people with the "chitrioeasy" permission get in
/// (Administrators and the Shop Owner role).
/// </summary>
[AutoValidateAntiforgeryToken]
public class EasyController : ModuleController
{
    public const string LangCookie = "chitrio_easy_lang";
    private const long MaxPhotoBytes = 12L * 1024 * 1024;
    private const int PageSize = 40;

    private readonly SmartDbContext _db;
    private readonly IMediaService _media;
    private readonly IUrlService _urlService;
    private readonly ILocalizedEntityService _localized;
    private readonly IOrderProcessingService _orders;
    private readonly ISettingService _settingService;
    private readonly EasySettings _settings;
    private readonly CatalogService _catalog;
    private readonly IMessageFactory _messageFactory;

    public EasyController(
        SmartDbContext db,
        IMediaService media,
        IUrlService urlService,
        ILocalizedEntityService localized,
        IOrderProcessingService orders,
        ISettingService settingService,
        EasySettings settings,
        CatalogService catalog,
        IMessageFactory messageFactory)
    {
        _catalog = catalog;
        _messageFactory = messageFactory;
        _db = db;
        _media = media;
        _urlService = urlService;
        _localized = localized;
        _orders = orders;
        _settingService = settingService;
        _settings = settings;
    }

    // ------------------------------------------------------------------------------------------ gate --

    private static readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase) { nameof(Summary), nameof(Manifest), nameof(Lang) };

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var action = context.ActionDescriptor.RouteValues.TryGetValue("action", out var a) ? a : "";
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        if (!_open.Contains(action))
        {
            var customer = Services.WorkContext.CurrentCustomer;
            if (!customer.IsRegistered())
            {
                var back = Request.Path + Request.QueryString;
                context.Result = Redirect("/login?returnUrl=" + Uri.EscapeDataString(back));
                return;
            }
            if (!await Services.Permissions.AuthorizeAsync(EasyPermissions.Self))
            {
                var m = await PageAsync<EasyPage>("", "denied_title");
                context.Result = View("Denied", m);
                return;
            }
            // Each action also needs its core permission (products, orders, settings) - see EasyAccess.
            var need = EasyAccess.Required(false, action, context.ActionArguments, HttpMethods.IsPost(Request.Method));
            if (need.Length > 0 && !await EasyAccess.AllowedAsync(Services.Permissions, need))
            {
                Flash("no_perm", "err");
                context.Result = LocalRedirect(EasyAccess.BackUrl(Request));
                return;
            }
        }
        await next();
    }

    private PackGate _gate;
    /// <summary>Country gate of this request (India shops: everything as before).</summary>
    private PackGate Gate => _gate ??= EasyCountry.Gate(HttpContext);

    private string CurrentLang()
    {
        if (!Gate.Hindi) return EasyText.English;
        var c = Request.Cookies[LangCookie];
        if (c is EasyText.English or EasyText.Hindi) return c;
        var wl = Services.WorkContext.WorkingLanguage?.UniqueSeoCode;
        return string.Equals(wl, "en", StringComparison.OrdinalIgnoreCase) && Request.Cookies.ContainsKey(LangCookie) ? EasyText.English : EasyText.Hindi;
    }

    private async Task<T> PageAsync<T>(string tab, string titleKey) where T : EasyPage, new()
    {
        var store = Services.StoreContext.CurrentStore;
        var info = await Services.SettingFactory.LoadSettingsAsync<StoreInformationSettings>(store.Id);
        var m = new T
        {
            Lang = CurrentLang(),
            ShopName = CleanShopName(store.Name),
            ShopUrl = store.GetBaseUrl(),
            Tab = tab,
            StoreClosed = info.StoreClosed,
            CanFullAdmin = await Services.Permissions.AuthorizeAsync(Permissions.System.AccessBackend),
            Can = await EasyAccess.LoadAsync(HttpContext, Services.Permissions),
        };
        EasyCountry.Apply(m, HttpContext, Services);
        m.Title = m.T(titleKey);
        if (tab.HasValue())
        {
            m.Waiting = await _db.Orders.CountAsync(o => !o.Deleted && (o.OrderStatusId == (int)OrderStatus.Pending
                || (o.OrderStatusId == (int)OrderStatus.Processing && (o.ShippingStatusId == (int)ShippingStatus.NotYetShipped || o.ShippingStatusId == (int)ShippingStatus.PartiallyShipped))));
        }
        if (TempData["easy_flash"] is string f)
        {
            m.Flash = TempData["easy_flash_args"] is string fa ? m.T(f, fa.Split('\u001f')) : m.T(f);
            m.FlashTone = TempData["easy_tone"] as string ?? "ok";
        }
        return m;
    }

    private void Flash(string key, string tone = "ok")
    {
        TempData["easy_flash"] = key;
        TempData["easy_tone"] = tone;
    }

    internal static string CleanShopName(string name)
        => System.Text.RegularExpressions.Regex.Replace(name ?? "", @"\s*\(Demo\)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    [HttpGet, Route("easy/lang/{code}")]
    public IActionResult Lang(string code, string r = null)
    {
        Response.Cookies.Append(LangCookie, EasyText.Norm(code), new CookieOptions
        {
            Expires = DateTimeOffset.UtcNow.AddYears(1), HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax, Secure = Request.IsHttps
        });
        return LocalRedirect(r.HasValue() && r.StartsWith("/easy", StringComparison.OrdinalIgnoreCase) ? r : "/easy");
    }

    // ------------------------------------------------------------------------------------------ home --

    [HttpGet, Route("easy")]
    public async Task<IActionResult> Index()
    {
        var m = await PageAsync<HomeModel>("home", "app");
        m.Day = await BuildDayAsync(m.ShopName, m.ShopUrl);
        var todo = await OrderQuery()
            .Where(o => o.OrderStatusId == (int)OrderStatus.Pending
                || (o.OrderStatusId == (int)OrderStatus.Processing && (o.ShippingStatusId == (int)ShippingStatus.NotYetShipped || o.ShippingStatusId == (int)ShippingStatus.PartiallyShipped)))
            .OrderBy(o => o.CreatedOnUtc)
            .Take(3)
            .ToListAsync();
        m.Todo = await CardsAsync(todo, m.Lang);
        m.ProductCount = await _db.Products.CountAsync(p => !p.Deleted && p.Visibility != ProductVisibility.Hidden);
        m.AiReady = await AiReadyAsync();
        return View(m);
    }

    private async Task<EasyDay> BuildDayAsync(string shopName, string shopUrl)
    {
        var now = DateTime.UtcNow;
        int offset = Gate.UtcOffsetMinutes(now);
        var start = EasyOrderFlow.TodayStartUtc(now, offset);
        var today = await _db.Orders.AsNoTracking()
            .Where(o => !o.Deleted && o.CreatedOnUtc >= start && o.OrderStatusId != (int)OrderStatus.Cancelled)
            .Select(o => o.OrderTotal)
            .ToListAsync();
        var open = await _db.Orders.AsNoTracking()
            .Where(o => !o.Deleted && (o.OrderStatusId == (int)OrderStatus.Pending || o.OrderStatusId == (int)OrderStatus.Processing))
            .Select(o => new { o.OrderStatusId, o.ShippingStatusId })
            .ToListAsync();
        int thr = Math.Max(1, _settings.LowStockThreshold);
        // Variant-aware: "Kurta (M / Red)" counts as its own line (catalog power pack).
        var low = await _catalog.LowStockLinesAsync(thr, 10);
        var outCount = await _catalog.OutOfStockCountAsync();
        var (codOk, codStopped) = await EasyCod.SinceAsync(_db, start);

        return new EasyDay
        {
            ShopName = shopName,
            DateIst = now.AddMinutes(offset).Date,
            Orders = today.Count,
            Sales = today.Sum(),
            NewOrders = open.Count(x => x.OrderStatusId == (int)OrderStatus.Pending),
            ToShip = open.Count(x => x.OrderStatusId == (int)OrderStatus.Processing && (x.ShippingStatusId == (int)ShippingStatus.NotYetShipped || x.ShippingStatusId == (int)ShippingStatus.PartiallyShipped)),
            OnTheWay = open.Count(x => x.ShippingStatusId == (int)ShippingStatus.Shipped),
            LowStock = low,
            OutOfStock = outCount,
            AppUrl = shopUrl.TrimEnd('/') + "/easy",
            CodConfirmed = codOk,
            CodStopped = codStopped,
        };
    }

    // ------------------------------------------------------------------------------------------ orders --

    private IQueryable<Order> OrderQuery()
        => _db.Orders
            .Include(o => o.ShippingAddress)
            .Include(o => o.BillingAddress)
            .Include(o => o.OrderItems).ThenInclude(i => i.Product)
            .Where(o => !o.Deleted);

    private async Task<List<OrderCard>> CardsAsync(List<Order> orders, string lang)
    {
        var now = DateTime.UtcNow;
        var picIds = orders.SelectMany(o => o.OrderItems).Select(i => i.Product?.MainPictureId).Where(x => x.HasValue).Select(x => x.Value).Distinct().ToArray();
        var thumbs = await ThumbsAsync(picIds, 128);
        // "Packed" is marked from the WhatsApp owner page (Chitrio.WhatsApp) as a generic attribute on the order.
        var orderIds = orders.Select(o => o.Id).ToArray();
        var packedIds = (await _db.GenericAttributes.AsNoTracking()
            .Where(a => a.KeyGroup == "Order" && a.Key == EasyOrderFlow.PackedKey && orderIds.Contains(a.EntityId) && a.Value != null && a.Value != "")
            .Select(a => a.EntityId).ToListAsync()).ToHashSet();
        return orders.Select(o =>
        {
            var addr = o.ShippingAddress ?? o.BillingAddress;
            var first = o.OrderItems.FirstOrDefault();
            var items = o.OrderItems.Select(i => $"{i.Product?.Name ?? i.Sku} x{i.Quantity}").ToList();
            return new OrderCard
            {
                Id = o.Id,
                Number = o.OrderNumber.NullEmpty() ?? o.Id.ToString(),
                Buyer = $"{addr?.FirstName} {addr?.LastName}".Trim().NullEmpty() ?? addr?.Email ?? "",
                City = addr?.City,
                Phone = addr?.PhoneNumber,
                ItemCount = o.OrderItems.Sum(i => i.Quantity),
                ItemsLine = string.Join(", ", items.Take(3)) + (items.Count > 3 ? $" +{items.Count - 3}" : ""),
                Thumb = first?.Product?.MainPictureId is int pid && thumbs.TryGetValue(pid, out var u) ? u : null,
                Total = o.OrderTotal,
                Cod = EasyOrderFlow.IsCod(o.PaymentMethodSystemName),
                IsPaid = o.PaymentStatus == PaymentStatus.Paid,
                StatusKey = EasyOrderFlow.StatusKey(o.OrderStatus, o.ShippingStatus, o.PaymentStatus, packedIds.Contains(o.Id)),
                Tone = EasyOrderFlow.StatusTone(o.OrderStatus, o.ShippingStatus, o.PaymentStatus),
                Next = EasyOrderFlow.NextStep(o.OrderStatus, o.ShippingStatus, o.PaymentStatus),
                Ago = EasyOrderFlow.Ago(lang, o.CreatedOnUtc, now),
            };
        }).ToList();
    }

    private async Task<Dictionary<int, string>> ThumbsAsync(int[] fileIds, int size)
    {
        var result = new Dictionary<int, string>();
        if (fileIds.Length == 0) return result;
        var files = await _media.GetFilesByIdsAsync(fileIds);
        foreach (var f in files)
        {
            result[f.Id] = _media.GetUrl(f, size, null, false);
        }
        return result;
    }

    [HttpGet, Route("easy/orders")]
    public async Task<IActionResult> Orders(string f = null)
    {
        var m = await PageAsync<OrdersModel>("orders", "orders_title");
        var counts = await _db.Orders.AsNoTracking().Where(o => !o.Deleted)
            .Select(o => new { o.OrderStatusId, o.ShippingStatusId, o.PaymentStatusId }).ToListAsync();
        string TabOf(int os, int ss, int ps) => EasyOrderFlow.Tab((OrderStatus)os, (ShippingStatus)ss, (PaymentStatus)ps);
        m.Counts = new()
        {
            ["new"] = counts.Count(x => TabOf(x.OrderStatusId, x.ShippingStatusId, x.PaymentStatusId) == "new"),
            ["ship"] = counts.Count(x => TabOf(x.OrderStatusId, x.ShippingStatusId, x.PaymentStatusId) == "ship"),
            ["way"] = counts.Count(x => TabOf(x.OrderStatusId, x.ShippingStatusId, x.PaymentStatusId) == "way"),
        };
        // Default tab: the first one with work in it.
        m.Filter = f is "new" or "ship" or "way" or "all" ? f
            : m.Counts["new"] > 0 ? "new" : m.Counts["ship"] > 0 ? "ship" : m.Counts["way"] > 0 ? "way" : "all";

        var q = OrderQuery();
        q = m.Filter switch
        {
            "new" => q.Where(o => o.OrderStatusId == (int)OrderStatus.Pending),
            "ship" => q.Where(o => o.OrderStatusId == (int)OrderStatus.Processing && (o.ShippingStatusId == (int)ShippingStatus.NotYetShipped || o.ShippingStatusId == (int)ShippingStatus.PartiallyShipped)),
            "way" => q.Where(o => o.OrderStatusId == (int)OrderStatus.Processing && o.ShippingStatusId == (int)ShippingStatus.Shipped),
            _ => q
        };
        var list = m.Filter == "all"
            ? await q.OrderByDescending(o => o.CreatedOnUtc).Take(60).ToListAsync()
            : await q.OrderBy(o => o.CreatedOnUtc).Take(60).ToListAsync();
        m.Orders = await CardsAsync(list, m.Lang);
        return View(m);
    }

    [HttpGet, Route("easy/orders/{id:int}")]
    public async Task<IActionResult> OrderDetail(int id)
    {
        var o = await OrderQuery().Include(x => x.ShippingAddress).ThenInclude(a => a.StateProvince).FirstOrDefaultAsync(x => x.Id == id);
        if (o == null) return RedirectToAction(nameof(Orders));
        var m = await PageAsync<OrderDetailModel>("orders", "orders_title");
        m.Card = (await CardsAsync(new List<Order> { o }, m.Lang))[0];
        m.Title = m.T("order_no", m.Card.Number);
        var thumbs = await ThumbsAsync(o.OrderItems.Select(i => i.Product?.MainPictureId).Where(x => x.HasValue).Select(x => x.Value).Distinct().ToArray(), 128);
        m.Lines = o.OrderItems.Select(i => new OrderLine
        {
            Name = i.Product?.Name ?? i.Sku,
            Qty = i.Quantity,
            Price = i.PriceInclTax,
            Thumb = i.Product?.MainPictureId is int pid && thumbs.TryGetValue(pid, out var u) ? u : null,
            Attributes = HtmlToText(i.AttributeDescription),
        }).ToList();
        var a = o.ShippingAddress ?? o.BillingAddress;
        if (a != null)
        {
            m.AddressLines = string.Join("\n", new[]
            {
                $"{a.FirstName} {a.LastName}".Trim(), a.Address1, a.Address2,
                string.Join(", ", new[] { a.City, a.StateProvince?.Name, a.ZipPostalCode }.Where(x => x.HasValue())),
            }.Where(x => x.HasValue()));
        }
        m.PaymentLine = m.Card.Cod
            ? m.T("cod") + " · " + (m.Card.IsPaid ? m.T("paid") : m.T("not_paid"))
            : (m.Card.IsPaid ? m.T("prepaid") : m.T("not_paid"));
        m.BuyerNote = o.CustomerOrderComment;
        m.CanCancel = EasyOrderFlow.CanCancel(o.OrderStatus, o.ShippingStatus);
        m.WaText = m.T("wa_hello", m.Card.Buyer, m.ShopName, m.Card.Number);
        m.Created = o.CreatedOnUtc.AddMinutes(m.UtcOffsetMinutes).ToString("d MMM, h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        return View(m);
    }

    private static string HtmlToText(string html)
    {
        if (html.IsEmpty()) return null;
        var t = System.Text.RegularExpressions.Regex.Replace(html, "<br\\s*/?>", ", ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        t = System.Text.RegularExpressions.Regex.Replace(t, "<[^>]+>", "");
        return System.Net.WebUtility.HtmlDecode(t).Trim(' ', ',');
    }

    /// <summary>
    /// Moves the order one step. <paramref name="expect"/> is the step the owner saw; if the order moved meanwhile
    /// (double tap, WhatsApp button, another phone) nothing happens and the latest state is shown.
    /// </summary>
    [HttpPost, Route("easy/orders/{id:int}/next")]
    public async Task<IActionResult> Next(int id, EasyStep expect, string back = null)
    {
        var o = await _db.Orders
            .Include(x => x.OrderItems).ThenInclude(i => i.Product)
            .Include(x => x.Shipments).ThenInclude(s => s.ShipmentItems)
            .FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (o == null) return RedirectToAction(nameof(Orders));

        var step = EasyOrderFlow.NextStep(o.OrderStatus, o.ShippingStatus, o.PaymentStatus);
        if (step != expect || step == EasyStep.None)
        {
            Flash("stale_step", "info");
            return BackTo(back, id);
        }

        var who = Services.WorkContext.CurrentCustomer;
        try
        {
            switch (step)
            {
                case EasyStep.Accept:
                    o.OrderStatus = OrderStatus.Processing;
                    o.AddOrderNote($"Accepted in Easy mode by {who.Email ?? who.Username}.");
                    await _db.SaveChangesAsync();
                    break;
                case EasyStep.Ship:
                    var shipment = await _orders.AddShipmentAsync(o, null, null, null, null);
                    if (shipment != null)
                    {
                        await _orders.ShipAsync(shipment, true);
                    }
                    else
                    {
                        // Nothing left to put in a parcel (e.g. all items already in a shipment): ship the open ones.
                        foreach (var s in o.Shipments.Where(s => s.ShippedDateUtc == null).ToList())
                        {
                            await _orders.ShipAsync(s, true);
                        }
                    }
                    break;
                case EasyStep.Deliver:
                    foreach (var s in o.Shipments.Where(s => s.DeliveryDateUtc == null).ToList())
                    {
                        if (s.ShippedDateUtc == null) await _orders.ShipAsync(s, false);
                        await _orders.DeliverAsync(s, true);
                    }
                    break;
                case EasyStep.Paid:
                    await _orders.MarkOrderAsPaidAsync(o);
                    break;
                case EasyStep.Complete:
                    await _orders.CompleteOrderAsync(o);
                    break;
            }
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Easy mode step {Step} failed for order {OrderId}", step, id);
            Flash("step_failed", "err");
            return BackTo(back, id);
        }

        Flash("done_" + step.ToString().ToLowerInvariant());
        return BackTo(back, id);
    }

    internal const int CancelReasonMin = 5, CancelReasonMax = 500;

    /// <summary>
    /// Cancels the order. A reason (5-500 characters) is required: it is kept as an order note and sent to the buyer
    /// with the "Order cancelled" mail (model part OrderNote.Text). The mail is queued here exactly once, so the core
    /// cancel runs with notifyCustomer: false.
    /// </summary>
    [HttpPost, Route("easy/orders/{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id, string reason = null)
    {
        var o = await _db.Orders
            .Include(x => x.Customer)
            .Include(x => x.OrderItems).ThenInclude(i => i.Product)
            .FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (o == null) return RedirectToAction(nameof(Orders));
        if (!EasyOrderFlow.CanCancel(o.OrderStatus, o.ShippingStatus))
        {
            Flash("stale_step", "info");
            return BackTo(null, id);
        }

        reason = CleanReason(reason);
        if (reason.Length < CancelReasonMin)
        {
            Flash("cancel_reason_short", "err");
            return BackTo(null, id);
        }
        if (reason.Length > CancelReasonMax)
        {
            Flash("cancel_reason_long", "err");
            return BackTo(null, id);
        }

        var who = Services.WorkContext.CurrentCustomer;
        try
        {
            await _orders.CancelOrderAsync(o, false);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Easy mode cancel failed for order {OrderId}", id);
            Flash("step_failed", "err");
            return BackTo(null, id);
        }

        // Notes are rendered as HTML (admin + buyer order page), so the free text is encoded.
        var enc = System.Net.WebUtility.HtmlEncode(reason);
        o.AddOrderNote($"रद्द करने की वजह / Cancel reason: {enc} (Easy mode, by {System.Net.WebUtility.HtmlEncode(who.Email ?? who.Username)})", false);
        try
        {
            // Transient note: only feeds {{ OrderNote.Text }} in the mail template, never saved.
            var mailNote = new OrderNote { OrderId = o.Id, Note = enc, DisplayToCustomer = true, CreatedOnUtc = DateTime.UtcNow };
            var msg = await _messageFactory.CreateMessageAsync(
                MessageContext.Create(MessageTemplateNames.OrderCancelledCustomer, o.CustomerLanguageId, o.StoreId, o.Customer),
                true,
                o,
                mailNote);
            if (msg?.Email?.Id != null)
            {
                o.AddOrderNote(T("Admin.OrderNotice.CustomerCancelledEmailQueued", msg.Email.Id));
            }
        }
        catch (Exception ex)
        {
            // The order is cancelled already; a mail problem must not look like a failed cancel.
            Logger.LogError(ex, "Easy mode cancel mail failed for order {OrderId}", id);
        }
        await _db.SaveChangesAsync();
        Flash("done_cancel");
        return BackTo(null, id);
    }

    internal static string CleanReason(string reason)
        => new string((reason ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();

    private IActionResult BackTo(string back, int id)
        => back.HasValue() && back.StartsWith("/easy", StringComparison.OrdinalIgnoreCase) && !back.StartsWith("//")
            ? LocalRedirect(back)
            : LocalRedirect($"/easy/orders/{id}");

    // ------------------------------------------------------------------------------------------ products --

    [HttpGet, Route("easy/products")]
    public async Task<IActionResult> Products(string q = null, string f = null, int page = 1, string sel = null)
    {
        var m = await PageAsync<ProductsModel>("products", "products_title");
        m.Q = q?.Trim();
        m.Filter = f is "out" or "low" or "hidden" ? f : "all";
        m.Page = Math.Max(1, page);
        int thr = Math.Max(1, _settings.LowStockThreshold);
        const int manage = (int)ManageInventoryMethod.ManageStock;
        const int byAttr = (int)ManageInventoryMethod.ManageStockByAttributes;
        m.Select = sel is "1" or "true" or "True";
        if (TempData["easy_undo"] is string undo) m.Undo = undo;

        // Drafts from "many photos" are not in the list until published.
        var draftIds = _db.GenericAttributes.Where(a => a.KeyGroup == nameof(Product) && a.Key == CatalogService.DraftKey && a.Value == "1").Select(a => a.EntityId);
        var baseQ = _db.Products.AsNoTracking().Where(p => !p.Deleted && p.Visibility != ProductVisibility.Hidden && !draftIds.Contains(p.Id));
        var combos = _db.ProductVariantAttributeCombinations;
        System.Linq.Expressions.Expression<Func<Product, bool>> isOut = p =>
            (p.ManageInventoryMethodId == manage && p.StockQuantity <= 0)
            || (p.ManageInventoryMethodId == byAttr && !combos.Any(c => c.ProductId == p.Id && c.IsActive && (c.StockQuantity > 0 || c.AllowOutOfStockOrders)));
        System.Linq.Expressions.Expression<Func<Product, bool>> isLow = p =>
            (p.ManageInventoryMethodId == manage && p.StockQuantity > 0 && p.StockQuantity <= thr)
            || (p.ManageInventoryMethodId == byAttr && combos.Any(c => c.ProductId == p.Id && c.IsActive && !c.AllowOutOfStockOrders && c.StockQuantity <= thr)
                && combos.Any(c => c.ProductId == p.Id && c.IsActive && (c.StockQuantity > 0 || c.AllowOutOfStockOrders)));
        m.Counts = new()
        {
            ["out"] = await baseQ.CountAsync(isOut),
            ["low"] = await baseQ.CountAsync(isLow),
            ["hidden"] = await baseQ.CountAsync(p => !p.Published),
        };
        m.Drafts = await _db.Products.CountAsync(p => !p.Deleted && draftIds.Contains(p.Id));
        var query = baseQ;
        if (m.Q.HasValue())
        {
            var code = CatalogCore.NormCode(m.Q);
            query = query.Where(p => p.Name.Contains(m.Q) || p.Sku.Contains(m.Q) || p.Gtin == code || combos.Any(c => c.ProductId == p.Id && (c.Sku == code || c.Gtin == code)));
        }
        query = m.Filter switch
        {
            "out" => query.Where(isOut),
            "low" => query.Where(isLow),
            "hidden" => query.Where(p => !p.Published),
            _ => query
        };
        var rows = await query.OrderByDescending(p => p.UpdatedOnUtc).ThenByDescending(p => p.Id)
            .Skip((m.Page - 1) * PageSize).Take(PageSize + 1)
            .Select(p => new { p.Id, p.Name, p.Price, p.ComparePrice, p.MainPictureId, p.Published, p.ManageInventoryMethodId, p.StockQuantity })
            .ToListAsync();
        m.More = rows.Count > PageSize;
        rows = rows.Take(PageSize).ToList();
        var thumbs = await ThumbsAsync(rows.Where(r => r.MainPictureId.HasValue).Select(r => r.MainPictureId.Value).Distinct().ToArray(), 128);
        var stock = await _catalog.StockAsync(rows.Select(r => r.Id).ToList(), thr);
        m.Products = rows.Select(r =>
        {
            var si = stock.GetValueOrDefault(r.Id);
            return new ProductRow
            {
                Id = r.Id,
                Name = r.Name,
                Price = r.Price,
                ComparePrice = r.ComparePrice,
                Thumb = r.MainPictureId is int pid && thumbs.TryGetValue(pid, out var u) ? u : null,
                Published = r.Published,
                Out = si?.Out ?? false,
                Qty = si?.Tracked == true ? si.Total : null,
                Low = si?.Low ?? false,
                Variants = si?.Variants ?? 0,
            };
        }).ToList();
        return View(m);
    }

    /// <summary>One-tap "out of stock" / "back in stock" from the list.</summary>
    [HttpPost, Route("easy/products/{id:int}/stock")]
    public async Task<IActionResult> Stock(int id, bool inStock, string back = null)
    {
        var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (p?.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes) return LocalRedirect($"/easy/products/{id}/variants#grid");
        if (p != null)
        {
            if (inStock)
            {
                // Back in stock: if the owner never counted pieces, it is simply "always available" again.
                if (p.ManageInventoryMethod == ManageInventoryMethod.ManageStock && p.StockQuantity <= 0)
                {
                    p.ManageInventoryMethod = ManageInventoryMethod.DontManageStock;
                }
            }
            else
            {
                SetStock(p, "out", 0);
            }
            if (_settings.AutoHideOutOfStock) CatalogService.AutoHide(p);
            p.UpdatedOnUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            Flash("saved");
        }
        return back.HasValue() && back.StartsWith("/easy", StringComparison.OrdinalIgnoreCase) && !back.StartsWith("//") ? LocalRedirect(back) : LocalRedirect("/easy/products");
    }

    private static void SetStock(Product p, string mode, int qty)
    {
        switch (mode)
        {
            case "out":
                p.ManageInventoryMethod = ManageInventoryMethod.ManageStock;
                p.StockQuantity = 0;
                p.BackorderMode = BackorderMode.NoBackorders;
                p.DisplayStockAvailability = true;
                break;
            case "count":
                p.ManageInventoryMethod = ManageInventoryMethod.ManageStock;
                p.StockQuantity = Math.Max(0, qty);
                p.BackorderMode = BackorderMode.NoBackorders;
                p.DisplayStockAvailability = true;
                p.MinStockQuantity = 0;
                break;
            default:
                p.ManageInventoryMethod = ManageInventoryMethod.DontManageStock;
                break;
        }
    }

    [HttpGet, Route("easy/products/new")]
    public async Task<IActionResult> NewProduct(int? cat = null, string barcode = null)
    {
        var m = await PageAsync<ProductEditModel>("products", "new_product");
        m.CategoryId = cat ?? 0;
        m.Barcode = CatalogCore.NormCode(barcode).NullEmpty();
        await FillEditAsync(m);
        return View("Product", m);
    }

    [HttpGet, Route("easy/products/{id:int}")]
    public async Task<IActionResult> EditProduct(int id)
    {
        var p = await _db.Products.Include(x => x.ProductCategories).FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (p == null) return LocalRedirect("/easy/products");
        var m = await PageAsync<ProductEditModel>("products", "edit_product");
        m.Id = p.Id;
        m.Name = p.Name;
        m.Price = p.Price;
        m.ComparePrice = p.ComparePrice > 0 ? p.ComparePrice : null;
        m.CategoryId = p.ProductCategories.OrderBy(x => x.DisplayOrder).Select(x => x.CategoryId).FirstOrDefault();
        m.Desc = p.ShortDescription;
        m.Published = p.Published;
        m.StockMode = p.ManageInventoryMethod != ManageInventoryMethod.ManageStock ? "always" : (p.StockQuantity <= 0 ? "out" : "count");
        m.StockQty = p.ManageInventoryMethod == ManageInventoryMethod.ManageStock && p.StockQuantity > 0 ? p.StockQuantity : null;
        if (p.MainPictureId.HasValue) m.PhotoUrl = await _media.GetUrlAsync(p.MainPictureId, 680, null, false);
        var hiId = await HindiIdAsync();
        if (hiId.HasValue)
        {
            m.NameHi = await _localized.GetLocalizedValueAsync(hiId.Value, p.Id, nameof(Product), nameof(Product.Name));
            m.DescHi = await _localized.GetLocalizedValueAsync(hiId.Value, p.Id, nameof(Product), nameof(Product.ShortDescription));
        }
        var slug = await _urlService.GetActiveSlugAsync(p.Id, nameof(Product), 0);
        if (slug.HasValue()) m.PublicUrl = "/" + slug;
        m.Sku = p.Sku;
        m.Barcode = p.Gtin;
        m.Hsn = p.CustomsTariffNumber;
        m.TaxCategoryId = p.TaxCategoryId;
        m.Tags = string.Join(", ", await _db.Products.Where(x => x.Id == p.Id).SelectMany(x => x.ProductTags).Select(t => t.Name).ToListAsync());
        m.PhotoCount = await _db.ProductMediaFiles.CountAsync(x => x.ProductId == p.Id);
        if (p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes)
        {
            var vars = await _catalog.VariantsAsync(p.Id);
            m.VariantCount = vars.Count;
            m.VariantStock = vars.Where(v => v.Active).Sum(v => Math.Max(0, v.Stock));
            var opts = await _catalog.OptionsAsync(p.Id);
            m.VariantSummary = string.Join(" · ", opts.Select(o => string.Join(" ", o.ProductVariantAttributeValues.OrderBy(v => v.DisplayOrder).Select(v => v.Name).Take(6))
                + (o.ProductVariantAttributeValues.Count > 6 ? " +" + (o.ProductVariantAttributeValues.Count - 6) : "")));
        }
        await FillEditAsync(m);
        return View("Product", m);
    }

    private async Task FillEditAsync(ProductEditModel m)
    {
        m.Categories = (await _db.Categories.AsNoTracking().Where(c => !c.Deleted).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name)
            .Select(c => new { c.Id, c.Name }).ToListAsync()).Select(c => (c.Id, c.Name)).ToList();
        m.HasHindi = Gate.Hindi && (await HindiIdAsync()).HasValue;
        m.AiReady = await AiReadyAsync();
        m.TaxCategories = (await _db.TaxCategories.AsNoTracking().OrderBy(t => t.DisplayOrder).ThenBy(t => t.Name).Select(t => new { t.Id, t.Name }).ToListAsync())
            .Select(t => (t.Id, t.Name)).ToList();
        if (m.Id == 0 && m.TaxCategoryId == 0) m.TaxCategoryId = await _catalog.DefaultTaxCategoryAsync();
        var tax = await Services.SettingFactory.LoadSettingsAsync<Smartstore.Core.Checkout.Tax.TaxSettings>();
        m.PricesIncludeTax = tax.PricesIncludeTax;
        if (m.AiReady)
        {
            m.AiInfoUrl = "/admin/chitrioai/info";
            m.AiPhotoUrl = "/admin/chitrioai/photo";
        }
    }

    private Task<int?> HindiIdAsync()
        => _db.Languages.AsNoTracking().Where(l => l.Published && l.LanguageCulture.StartsWith("hi")).Select(l => (int?)l.Id).FirstOrDefaultAsync();

    /// <summary>The optional "fill from photo" button needs the Chitrio AI module with a key.</summary>
    private async Task<bool> AiReadyAsync()
    {
        try
        {
            var key = await _settingService.GetSettingByKeyAsync<string>("ChitrioAiSettings.ApiKey");
            return key.HasValue();
        }
        catch
        {
            return false;
        }
    }

    [HttpPost, Route("easy/products/save"), RequestSizeLimit(80_000_000)]
    public async Task<IActionResult> SaveProduct(ProductEditModel form, List<IFormFile> photo)
    {
        var m = await PageAsync<ProductEditModel>("products", form.Id > 0 ? "edit_product" : "new_product");
        // Copy posted values onto the page model (the base page fields stay server-side).
        m.Id = form.Id; m.Name = form.Name?.Trim(); m.NameHi = form.NameHi?.Trim(); m.Price = form.Price; m.ComparePrice = form.ComparePrice;
        m.CategoryId = form.CategoryId; m.NewCategory = form.NewCategory?.Trim(); m.StockMode = form.StockMode; m.StockQty = form.StockQty;
        m.Desc = form.Desc?.Trim(); m.DescHi = form.DescHi?.Trim(); m.Published = form.Published;
        m.Sku = CatalogCore.NormCode(form.Sku).NullEmpty(); m.Barcode = CatalogCore.NormCode(form.Barcode).NullEmpty(); m.Hsn = form.Hsn?.Trim().NullEmpty();
        m.TaxCategoryId = form.TaxCategoryId; m.Tags = form.Tags; m.AllowDuplicate = form.AllowDuplicate; m.MergeInto = form.MergeInto;

        Product p = null;
        if (m.Id > 0)
        {
            p = await _db.Products.Include(x => x.ProductCategories).Include(x => x.ProductMediaFiles).FirstOrDefaultAsync(x => x.Id == m.Id && !x.Deleted);
            if (p == null) return LocalRedirect("/easy/products");
        }
        bool variants = p?.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes;

        if (m.Name.IsEmpty()) m.Errors.Add(m.T("err_name"));
        if (m.Price is not > 0) m.Errors.Add(m.T("err_price"));
        if (m.Id == 0 && m.CategoryId <= 0 && m.NewCategory.IsEmpty() && m.MergeInto == 0) m.Errors.Add(m.T("err_cat"));
        var photos = (photo ?? new List<IFormFile>()).Where(f => f != null && f.Length > 0).Take(10).ToList();
        if (photos.Any(f => f.Length > MaxPhotoBytes || !(f.ContentType ?? "").StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
        {
            m.Errors.Add(m.T("err_photo"));
            photos = photos.Where(f => f.Length <= MaxPhotoBytes && (f.ContentType ?? "").StartsWith("image/", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        // The same code may not sit on two products (scanner + import rely on it).
        foreach (var (code, isSku) in new[] { (m.Sku, true), (m.Barcode, false) })
        {
            if (code == null) continue;
            var other = await _catalog.FindAsync(isSku ? code : null, isSku ? null : code, null, m.Id);
            if (other != null && other.By != "name" && other.Product.Id != m.Id && m.MergeInto == 0) m.Errors.Add(m.T("err_code_taken", code, other.Product.Name));
        }

        // New product that is already in the shop: offer to add the stock to it instead of a second copy.
        if (p == null && m.Errors.Count == 0 && !m.AllowDuplicate && m.MergeInto == 0)
        {
            var dup = await _catalog.FindAsync(m.Sku, m.Barcode, m.Name);
            if (dup != null)
            {
                var si = (await _catalog.StockAsync(new[] { dup.Product.Id }, Math.Max(1, _settings.LowStockThreshold))).GetValueOrDefault(dup.Product.Id);
                m.DupId = dup.Product.Id; m.DupName = dup.Product.Name; m.DupBy = dup.By; m.DupStock = si?.Tracked == true ? si.Total : null;
                if (dup.Product.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes) m.DupStock = null;
            }
        }
        if (m.Errors.Count > 0 || m.DupId > 0)
        {
            if (p?.MainPictureId != null) m.PhotoUrl = await _media.GetUrlAsync(p.MainPictureId, 680, null, false);
            await FillEditAsync(m);
            return View("Product", m);
        }

        if (p == null && m.MergeInto > 0)
        {
            var target = await _db.Products.FirstOrDefaultAsync(x => x.Id == m.MergeInto && !x.Deleted);
            if (target != null)
            {
                int? before = null, after = null;
                if (m.StockMode == "count" && (m.StockQty ?? 0) > 0 && target.ManageInventoryMethod != ManageInventoryMethod.ManageStockByAttributes)
                {
                    var r = await _catalog.ChangeStockAsync(target, null, "add", m.StockQty.Value, _settings.AutoHideOutOfStock);
                    before = r?.Old; after = r?.New;
                }
                foreach (var f in photos)
                {
                    await using var fs = f.OpenReadStream();
                    await _catalog.AddPhotoAsync(target, fs, f.ContentType, false);
                }
                if (before.HasValue) Flash2("merged_stock", target.Name, before, after);
                else Flash2("merged_photos", target.Name);
                return LocalRedirect(target.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes ? $"/easy/products/{target.Id}/variants#grid" : $"/easy/products/{target.Id}");
            }
        }

        bool isNew = p == null;
        if (isNew)
        {
            p = await _catalog.NewProductAsync(m.Name, m.Price.Value, m.Published);
            if (m.TaxCategoryId <= 0) m.TaxCategoryId = p.TaxCategoryId;
        }
        p.Name = m.Name.Truncate(400);
        p.Price = Math.Round(m.Price.Value, 2);
        p.ComparePrice = m.ComparePrice is > 0 && m.ComparePrice > m.Price ? Math.Round(m.ComparePrice.Value, 2) : 0;
        p.ShortDescription = m.Desc.NullEmpty();
        if (isNew && m.Desc.HasValue()) p.FullDescription = "<p>" + System.Net.WebUtility.HtmlEncode(m.Desc).Replace("\n", "<br />") + "</p>";
        p.Published = m.Published;
        p.Sku = m.Sku;
        p.Gtin = m.Barcode;
        p.CustomsTariffNumber = m.Hsn?.Truncate(30);
        if (m.TaxCategoryId > 0 && await _db.TaxCategories.AnyAsync(t => t.Id == m.TaxCategoryId)) p.TaxCategoryId = m.TaxCategoryId;
        if (!variants)
        {
            SetStock(p, m.StockMode is "out" or "count" ? m.StockMode : "always", m.StockQty ?? 0);
            if (m.StockMode == "count" && (m.StockQty ?? 0) <= 0) SetStock(p, "out", 0);
        }
        // Owner hid it himself: it must not come back by itself when stock returns.
        if (!m.Published) p.LowStockActivity = LowStockActivity.Nothing;
        else if (_settings.AutoHideOutOfStock) CatalogService.AutoHide(p);
        p.UpdatedOnUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        // Category: an existing one, or a new one typed by the owner (same name = same category).
        int catId = m.NewCategory.HasValue() ? await _catalog.CategoryIdAsync(m.NewCategory) : m.CategoryId;
        if (catId > 0 && await _db.Categories.AnyAsync(c => c.Id == catId && !c.Deleted))
        {
            await _catalog.SetMainCategoryAsync(p.Id, catId);
        }

        // Photos: the first new one becomes the main photo, the others join the gallery.
        for (int i = 0; i < photos.Count; i++)
        {
            await using var fs = photos[i].OpenReadStream();
            await _catalog.AddPhotoAsync(p, fs, photos[i].ContentType, i == 0);
        }
        if (form.Tags != null) await _catalog.SetTagsAsync(p, form.Tags.Split(','));

        var hiId = await HindiIdAsync();
        if (hiId.HasValue)
        {
            await _localized.ApplyLocalizedValueAsync(p, x => x.Name, m.NameHi ?? "", hiId.Value);
            await _localized.ApplyLocalizedValueAsync(p, x => x.ShortDescription, m.DescHi ?? "", hiId.Value);
            await _db.SaveChangesAsync();
        }

        Flash("saved");
        TempData["easy_saved_id"] = p.Id;
        return LocalRedirect(form.GoVariants && !variants ? $"/easy/products/{p.Id}/variants" : $"/easy/products/{p.Id}");
    }

    private void Flash2(string key, params object[] args)
    {
        TempData["easy_flash"] = key;
        TempData["easy_flash_args"] = string.Join("\u001f", args.Select(a => a?.ToString() ?? ""));
        TempData["easy_tone"] = "ok";
    }

    private async Task<int> DefaultTaxCategoryAsync()
    {
        // Same tax class as most products in this shop (GST pack sets them); 0 when there are none.
        var top = await _db.Products.AsNoTracking().Where(p => !p.Deleted && p.TaxCategoryId > 0)
            .GroupBy(p => p.TaxCategoryId).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefaultAsync();
        return top;
    }

    // ------------------------------------------------------------------------------------------ my shop --

    [HttpGet, Route("easy/shop")]
    public async Task<IActionResult> Shop()
    {
        var m = await PageAsync<ShopModel>("shop", "shop_title");
        var store = Services.StoreContext.CurrentStore;
        var contact = await Services.SettingFactory.LoadSettingsAsync<ContactDataSettings>(store.Id);
        m.Name = m.ShopName;
        m.Phone = contact.CompanyTelephoneNumber;
        m.WhatsApp = await _settingService.GetSettingByKeyAsync<string>("ChitrioStoreSettings.WhatsAppNumber", null, store.Id, true);
        m.Announcement = (await _settingService.GetSettingByKeyAsync<string>("ChitrioStoreSettings.Announcement", null, store.Id, true) ?? "").Replace("|", "\n");
        m.OwnerWhatsApp = _settings.OwnerWhatsApp;
        m.DailySummary = _settings.DailySummaryEnabled;
        m.Open = !m.StoreClosed;
        m.Products = await _db.Products.CountAsync(p => !p.Deleted && p.Visibility != ProductVisibility.Hidden);
        m.TotalOrders = await _db.Orders.CountAsync(o => !o.Deleted);
        return View(m);
    }

    [HttpPost, Route("easy/shop")]
    public async Task<IActionResult> Shop(ShopModel form)
    {
        var m = await PageAsync<ShopModel>("shop", "shop_title");
        var store = await _db.Stores.FirstOrDefaultAsync(s => s.Id == Services.StoreContext.CurrentStore.Id);

        static string Digits(string s) => new string((s ?? "").Where(char.IsDigit).ToArray());
        bool BadPhone(string s) => s.HasValue() && (Gate.IsIndia ? EasyOrderFlow.WaPhone(s).Length is not 12 : EasyCountry.Phone(Gate, s).Length < 10);
        if (form.Name.IsEmpty()) m.Errors.Add(m.T("err_name"));
        if (BadPhone(form.WhatsApp) || BadPhone(form.OwnerWhatsApp) || (form.Phone.HasValue() && Digits(form.Phone).Length < 8)) m.Errors.Add(m.T("err_phone"));
        if (m.Errors.Count > 0)
        {
            m.Name = form.Name; m.Phone = form.Phone; m.WhatsApp = form.WhatsApp; m.OwnerWhatsApp = form.OwnerWhatsApp;
            m.Announcement = form.Announcement; m.DailySummary = form.DailySummary; m.Open = form.Open;
            return View(m);
        }

        // The "(Demo)" suffix on demo stores is kept so the demo notice logic keeps working.
        var demo = (store.Name ?? "").EndsWith("(Demo)", StringComparison.OrdinalIgnoreCase);
        store.Name = form.Name.Trim().Truncate(400) + (demo ? " (Demo)" : "");
        await _settingService.ApplySettingAsync("CompanyInformationSettings.CompanyName", form.Name.Trim());
        await _settingService.ApplySettingAsync("ContactDataSettings.CompanyTelephoneNumber", (form.Phone ?? "").Trim());
        await _settingService.ApplySettingAsync("ChitrioStoreSettings.WhatsAppNumber", Digits(form.WhatsApp));
        var ann = string.Join("|", (form.Announcement ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Replace("|", " ")).Take(4));
        await _settingService.ApplySettingAsync("ChitrioStoreSettings.Announcement", ann);
        await _settingService.ApplySettingAsync("StoreInformationSettings.StoreClosed", !form.Open);
        await _settingService.ApplySettingAsync("EasySettings.OwnerWhatsApp", Digits(form.OwnerWhatsApp));
        await _settingService.ApplySettingAsync("EasySettings.DailySummaryEnabled", form.DailySummary);
        await _db.SaveChangesAsync();

        Flash("saved");
        return LocalRedirect("/easy/shop");
    }

    // ------------------------------------------------------------------------------------------ for Chitrio / phone --

    /// <summary>
    /// Daily 9 pm summary for the owner's WhatsApp. Pulled by Chitrio with the shop's secret token
    /// (EasySettings.SummaryToken); the store itself never sends messages.
    /// </summary>
    [HttpGet, Route("easy/summary.json"), IgnoreAntiforgeryToken]
    public async Task<IActionResult> Summary(string token)
    {
        var secret = _settings.SummaryToken;
        if (secret.IsEmpty() || token.IsEmpty()
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(secret)))
        {
            return NotFound();
        }
        var store = Services.StoreContext.CurrentStore;
        var day = await BuildDayAsync(CleanShopName(store.Name), store.GetBaseUrl());
        return Json(new
        {
            ok = true,
            shop = day.ShopName,
            date = day.DateIst.ToString("yyyy-MM-dd"),
            orders = day.Orders,
            sales = day.Sales,
            new_orders = day.NewOrders,
            to_ship = day.ToShip,
            on_the_way = day.OnTheWay,
            low_stock = day.LowStock.Select(x => new { name = x.Name, qty = x.Qty }),
            out_of_stock = day.OutOfStock,
            // Country gate: no WhatsApp summary where the country pack has WhatsApp off (the caller uses email there).
            send = _settings.DailySummaryEnabled && _settings.OwnerWhatsApp.HasValue() && (Gate.WhatsAppOrder || Gate.WhatsAppOptIn),
            owner_whatsapp = EasyCountry.Phone(Gate, _settings.OwnerWhatsApp),
            country = Gate.Country,
            currency = Gate.IsIndia ? "INR" : (Services.CurrencyService.PrimaryCurrency?.CurrencyCode ?? Gate.Currency),
            app_url = day.AppUrl,
            text_hi = EasySummary.Text(Gate.Hindi ? EasyText.Hindi : EasyText.English, day, SummaryMoney(), Gate.IsIndia || Gate.WhatsAppOrder || Gate.WhatsAppOptIn),
            text_en = EasySummary.Text(EasyText.English, day, SummaryMoney(), Gate.IsIndia || Gate.WhatsAppOrder || Gate.WhatsAppOptIn),
        });
    }

    private Func<decimal, string> SummaryMoney()
    {
        if (Gate.IsIndia) return null;
        var cur = Services.CurrencyService.PrimaryCurrency;
        return v => Services.CurrencyService.CreateMoney(v, cur).ToString();
    }

    /// <summary>"Add to home screen" for the owner app: opens straight at /easy.</summary>
    [HttpGet, Route("easy/manifest.webmanifest")]
    public IActionResult Manifest()
    {
        var name = CleanShopName(Services.StoreContext.CurrentStore.Name);
        const string b = "/Modules/Chitrio.Storefront/brand/";
        var manifest = new Dictionary<string, object>
        {
            ["id"] = "/easy",
            ["name"] = name + " (Owner)",
            ["short_name"] = Gate.Hindi ? "Meri Dukaan" : "My shop",
            ["start_url"] = "/easy?source=pwa",
            ["scope"] = "/easy",
            ["display"] = "standalone",
            ["orientation"] = "portrait",
            ["background_color"] = "#f6f4f1",
            ["theme_color"] = "#1f6f5c",
            ["icons"] = new object[]
            {
                new { src = b + "icon-192.png", sizes = "192x192", type = "image/png", purpose = "any" },
                new { src = b + "icon-512.png", sizes = "512x512", type = "image/png", purpose = "any" },
                new { src = b + "maskable-512.png", sizes = "512x512", type = "image/png", purpose = "maskable" }
            }
        };
        Response.Headers.CacheControl = "public, max-age=3600";
        return Content(JsonSerializer.Serialize(manifest), "application/manifest+json");
    }
}
