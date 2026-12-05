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

    public EasyController(
        SmartDbContext db,
        IMediaService media,
        IUrlService urlService,
        ILocalizedEntityService localized,
        IOrderProcessingService orders,
        ISettingService settingService,
        EasySettings settings)
    {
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
        }
        await next();
    }

    private string CurrentLang()
    {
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
        };
        m.Title = m.T(titleKey);
        if (tab.HasValue())
        {
            m.Waiting = await _db.Orders.CountAsync(o => !o.Deleted && (o.OrderStatusId == (int)OrderStatus.Pending
                || (o.OrderStatusId == (int)OrderStatus.Processing && (o.ShippingStatusId == (int)ShippingStatus.NotYetShipped || o.ShippingStatusId == (int)ShippingStatus.PartiallyShipped))));
        }
        if (TempData["easy_flash"] is string f)
        {
            m.Flash = m.T(f);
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
        var start = EasyOrderFlow.TodayStartUtc(now);
        var today = await _db.Orders.AsNoTracking()
            .Where(o => !o.Deleted && o.CreatedOnUtc >= start && o.OrderStatusId != (int)OrderStatus.Cancelled)
            .Select(o => o.OrderTotal)
            .ToListAsync();
        var open = await _db.Orders.AsNoTracking()
            .Where(o => !o.Deleted && (o.OrderStatusId == (int)OrderStatus.Pending || o.OrderStatusId == (int)OrderStatus.Processing))
            .Select(o => new { o.OrderStatusId, o.ShippingStatusId })
            .ToListAsync();
        int thr = Math.Max(1, _settings.LowStockThreshold);
        var low = await _db.Products.AsNoTracking()
            .Where(p => !p.Deleted && p.Published && p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStock && p.StockQuantity > 0 && p.StockQuantity <= thr)
            .OrderBy(p => p.StockQuantity)
            .Select(p => new { p.Name, p.StockQuantity })
            .Take(10)
            .ToListAsync();
        var outCount = await _db.Products.CountAsync(p => !p.Deleted && p.Published && p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStock && p.StockQuantity <= 0);

        return new EasyDay
        {
            ShopName = shopName,
            DateIst = now.AddMinutes(330).Date,
            Orders = today.Count,
            Sales = today.Sum(),
            NewOrders = open.Count(x => x.OrderStatusId == (int)OrderStatus.Pending),
            ToShip = open.Count(x => x.OrderStatusId == (int)OrderStatus.Processing && (x.ShippingStatusId == (int)ShippingStatus.NotYetShipped || x.ShippingStatusId == (int)ShippingStatus.PartiallyShipped)),
            OnTheWay = open.Count(x => x.ShippingStatusId == (int)ShippingStatus.Shipped),
            LowStock = low.Select(x => (x.Name, x.StockQuantity)).ToList(),
            OutOfStock = outCount,
            AppUrl = shopUrl.TrimEnd('/') + "/easy",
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
        m.Created = o.CreatedOnUtc.AddMinutes(330).ToString("d MMM, h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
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

    [HttpPost, Route("easy/orders/{id:int}/cancel")]
    public async Task<IActionResult> Cancel(int id)
    {
        var o = await _db.Orders.Include(x => x.OrderItems).ThenInclude(i => i.Product).FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (o == null) return RedirectToAction(nameof(Orders));
        if (!EasyOrderFlow.CanCancel(o.OrderStatus, o.ShippingStatus))
        {
            Flash("stale_step", "info");
            return BackTo(null, id);
        }
        try
        {
            await _orders.CancelOrderAsync(o, true);
            o.AddOrderNote("Cancelled in Easy mode.");
            await _db.SaveChangesAsync();
            Flash("done_cancel");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Easy mode cancel failed for order {OrderId}", id);
            Flash("step_failed", "err");
        }
        return BackTo(null, id);
    }

    private IActionResult BackTo(string back, int id)
        => back.HasValue() && back.StartsWith("/easy", StringComparison.OrdinalIgnoreCase) && !back.StartsWith("//")
            ? LocalRedirect(back)
            : LocalRedirect($"/easy/orders/{id}");

    // ------------------------------------------------------------------------------------------ products --

    [HttpGet, Route("easy/products")]
    public async Task<IActionResult> Products(string q = null, string f = null, int page = 1)
    {
        var m = await PageAsync<ProductsModel>("products", "products_title");
        m.Q = q?.Trim();
        m.Filter = f is "out" or "low" or "hidden" ? f : "all";
        m.Page = Math.Max(1, page);
        int thr = Math.Max(1, _settings.LowStockThreshold);
        const int manage = (int)ManageInventoryMethod.ManageStock;

        var baseQ = _db.Products.AsNoTracking().Where(p => !p.Deleted && p.Visibility != ProductVisibility.Hidden);
        m.Counts = new()
        {
            ["out"] = await baseQ.CountAsync(p => p.ManageInventoryMethodId == manage && p.StockQuantity <= 0),
            ["low"] = await baseQ.CountAsync(p => p.ManageInventoryMethodId == manage && p.StockQuantity > 0 && p.StockQuantity <= thr),
            ["hidden"] = await baseQ.CountAsync(p => !p.Published),
        };
        var query = baseQ;
        if (m.Q.HasValue()) query = query.Where(p => p.Name.Contains(m.Q) || p.Sku.Contains(m.Q));
        query = m.Filter switch
        {
            "out" => query.Where(p => p.ManageInventoryMethodId == manage && p.StockQuantity <= 0),
            "low" => query.Where(p => p.ManageInventoryMethodId == manage && p.StockQuantity > 0 && p.StockQuantity <= thr),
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
        m.Products = rows.Select(r => new ProductRow
        {
            Id = r.Id,
            Name = r.Name,
            Price = r.Price,
            ComparePrice = r.ComparePrice,
            Thumb = r.MainPictureId is int pid && thumbs.TryGetValue(pid, out var u) ? u : null,
            Published = r.Published,
            Out = r.ManageInventoryMethodId == manage && r.StockQuantity <= 0,
            Qty = r.ManageInventoryMethodId == manage ? r.StockQuantity : null,
            Low = r.ManageInventoryMethodId == manage && r.StockQuantity > 0 && r.StockQuantity <= thr,
        }).ToList();
        return View(m);
    }

    /// <summary>One-tap "out of stock" / "back in stock" from the list.</summary>
    [HttpPost, Route("easy/products/{id:int}/stock")]
    public async Task<IActionResult> Stock(int id, bool inStock, string back = null)
    {
        var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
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
    public async Task<IActionResult> NewProduct(int? cat = null)
    {
        var m = await PageAsync<ProductEditModel>("products", "new_product");
        m.CategoryId = cat ?? 0;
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
        if (p.MainPictureId.HasValue) m.PhotoUrl = await _media.GetUrlAsync(p.MainPictureId, 600, null, false);
        var hiId = await HindiIdAsync();
        if (hiId.HasValue)
        {
            m.NameHi = await _localized.GetLocalizedValueAsync(hiId.Value, p.Id, nameof(Product), nameof(Product.Name));
            m.DescHi = await _localized.GetLocalizedValueAsync(hiId.Value, p.Id, nameof(Product), nameof(Product.ShortDescription));
        }
        var slug = await _urlService.GetActiveSlugAsync(p.Id, nameof(Product), 0);
        if (slug.HasValue()) m.PublicUrl = "/" + slug;
        await FillEditAsync(m);
        return View("Product", m);
    }

    private async Task FillEditAsync(ProductEditModel m)
    {
        m.Categories = (await _db.Categories.AsNoTracking().Where(c => !c.Deleted).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name)
            .Select(c => new { c.Id, c.Name }).ToListAsync()).Select(c => (c.Id, c.Name)).ToList();
        m.HasHindi = (await HindiIdAsync()).HasValue;
        m.AiReady = await AiReadyAsync();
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

    [HttpPost, Route("easy/products/save"), RequestSizeLimit(14_000_000)]
    public async Task<IActionResult> SaveProduct(ProductEditModel form, IFormFile photo)
    {
        var m = await PageAsync<ProductEditModel>("products", form.Id > 0 ? "edit_product" : "new_product");
        // Copy posted values onto the page model (the base page fields stay server-side).
        m.Id = form.Id; m.Name = form.Name?.Trim(); m.NameHi = form.NameHi?.Trim(); m.Price = form.Price; m.ComparePrice = form.ComparePrice;
        m.CategoryId = form.CategoryId; m.NewCategory = form.NewCategory?.Trim(); m.StockMode = form.StockMode; m.StockQty = form.StockQty;
        m.Desc = form.Desc?.Trim(); m.DescHi = form.DescHi?.Trim(); m.Published = form.Published;

        Product p = null;
        if (m.Id > 0)
        {
            p = await _db.Products.Include(x => x.ProductCategories).Include(x => x.ProductMediaFiles).FirstOrDefaultAsync(x => x.Id == m.Id && !x.Deleted);
            if (p == null) return LocalRedirect("/easy/products");
        }

        if (m.Name.IsEmpty()) m.Errors.Add(m.T("err_name"));
        if (m.Price is not > 0) m.Errors.Add(m.T("err_price"));
        if (m.Id == 0 && m.CategoryId <= 0 && m.NewCategory.IsEmpty()) m.Errors.Add(m.T("err_cat"));
        bool photoOk = photo != null && photo.Length > 0;
        if (photoOk && (photo.Length > MaxPhotoBytes || !(photo.ContentType ?? "").StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
        {
            m.Errors.Add(m.T("err_photo"));
            photoOk = false;
        }
        if (m.Errors.Count > 0)
        {
            if (p?.MainPictureId != null) m.PhotoUrl = await _media.GetUrlAsync(p.MainPictureId, 600, null, false);
            await FillEditAsync(m);
            return View("Product", m);
        }

        bool isNew = p == null;
        if (isNew)
        {
            p = new Product
            {
                ProductType = ProductType.SimpleProduct,
                Visibility = ProductVisibility.Full,
                IsShippingEnabled = true,
                OrderMinimumQuantity = 1,
                OrderMaximumQuantity = 100,
                AllowCustomerReviews = true,
                TaxCategoryId = await DefaultTaxCategoryAsync(),
                CreatedOnUtc = DateTime.UtcNow,
            };
            _db.Products.Add(p);
        }
        p.Name = m.Name.Truncate(400);
        p.Price = Math.Round(m.Price.Value, 2);
        p.ComparePrice = m.ComparePrice is > 0 && m.ComparePrice > m.Price ? Math.Round(m.ComparePrice.Value, 2) : 0;
        p.ShortDescription = m.Desc.NullEmpty();
        if (isNew && m.Desc.HasValue()) p.FullDescription = "<p>" + System.Net.WebUtility.HtmlEncode(m.Desc).Replace("\n", "<br />") + "</p>";
        p.Published = m.Published;
        SetStock(p, m.StockMode is "out" or "count" ? m.StockMode : "always", m.StockQty ?? 0);
        if (m.StockMode == "count" && (m.StockQty ?? 0) <= 0) SetStock(p, "out", 0);
        p.UpdatedOnUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        if (isNew)
        {
            await _urlService.SaveSlugAsync(p, p.Name, true);
        }

        // Category: an existing one, or a new one typed by the owner.
        int catId = m.CategoryId;
        if (m.NewCategory.HasValue())
        {
            var name = m.NewCategory.Truncate(400);
            var cat = await _db.Categories.FirstOrDefaultAsync(c => c.Name == name && !c.Deleted);
            if (cat == null)
            {
                cat = new Category { Name = name, Published = true, ShowOnHomePage = true, DisplayOrder = 100, CreatedOnUtc = DateTime.UtcNow, UpdatedOnUtc = DateTime.UtcNow };
                _db.Categories.Add(cat);
                await _db.SaveChangesAsync();
                await _urlService.SaveSlugAsync(cat, name, true);
            }
            catId = cat.Id;
        }
        if (catId > 0 && await _db.Categories.AnyAsync(c => c.Id == catId && !c.Deleted))
        {
            var existing = await _db.ProductCategories.Where(x => x.ProductId == p.Id).ToListAsync();
            if (!existing.Any(x => x.CategoryId == catId))
            {
                // Easy mode keeps one main category: replace the first one, keep any extra ones set in the full admin.
                var main = existing.OrderBy(x => x.DisplayOrder).FirstOrDefault();
                if (main != null) _db.ProductCategories.Remove(main);
                _db.ProductCategories.Add(new ProductCategory { ProductId = p.Id, CategoryId = catId, DisplayOrder = 1 });
            }
        }

        if (photoOk)
        {
            var ext = (photo.ContentType ?? "").ToLowerInvariant() switch
            {
                "image/png" => "png",
                "image/webp" => "webp",
                "image/gif" => "gif",
                _ => "jpg"
            };
            var fileSlug = SlugUtility.Slugify(p.Name).NullEmpty() ?? "product";
            await using var s = photo.OpenReadStream();
            var file = await _media.SaveFileAsync($"catalog/{fileSlug.Truncate(60)}.{ext}", s, false, DuplicateFileHandling.Rename);
            var links = await _db.ProductMediaFiles.Where(x => x.ProductId == p.Id).ToListAsync();
            links.Each(x => x.DisplayOrder += 1);
            _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = p.Id, MediaFileId = file.Id, DisplayOrder = 1 });
            p.MainPictureId = file.Id;
            var cat = catId > 0 ? await _db.Categories.FindAsync(catId) : null;
            if (cat != null && cat.MediaFileId == null) cat.MediaFileId = file.Id;
        }
        await _db.SaveChangesAsync();

        var hiId = await HindiIdAsync();
        if (hiId.HasValue)
        {
            await _localized.ApplyLocalizedValueAsync(p, x => x.Name, m.NameHi ?? "", hiId.Value);
            await _localized.ApplyLocalizedValueAsync(p, x => x.ShortDescription, m.DescHi ?? "", hiId.Value);
            await _db.SaveChangesAsync();
        }

        Flash("saved");
        return LocalRedirect($"/easy/products/{p.Id}");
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
        bool BadPhone(string s) => s.HasValue() && EasyOrderFlow.WaPhone(s).Length is not 12;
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
            send = _settings.DailySummaryEnabled && _settings.OwnerWhatsApp.HasValue(),
            owner_whatsapp = EasyOrderFlow.WaPhone(_settings.OwnerWhatsApp),
            app_url = day.AppUrl,
            text_hi = EasySummary.Text(EasyText.Hindi, day),
            text_en = EasySummary.Text(EasyText.English, day),
        });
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
            ["short_name"] = "Meri Dukaan",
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
