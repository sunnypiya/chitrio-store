using System.Globalization;
using Chitrio.Easy.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core;
using Smartstore.Core.Catalog.Products;
using Microsoft.AspNetCore.Routing;
using Smartstore.Core.Catalog.Attributes;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Cart.Events;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Common.Services;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Events;

namespace Chitrio.Easy.Services;

/// <summary>Pure rules of the season limit (no database), so they can be tested on their own.</summary>
public static class SeasonRule
{
    public const string DefaultHi = "सीज़न सीमा: इस सीज़न ({2}) में एक किसान आईडी पर कुल {0} तक। आप पहले ही {1} ले चुके हैं। ज़्यादा चाहिए तो काउंटर पर प्रबंधक से बात करें।";
    public const string DefaultEn = "Season limit: up to {0} in total per Kisan ID this season ({2}). Already ordered: {1}. For more, please talk to the manager at the counter.";

    public static HashSet<int> ParseIds(string ids)
        => (ids ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0)
            .Where(i => i > 0).ToHashSet();

    public static DateTime? ParseDay(string s)
        => DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : null;

    /// <summary>The limit is active: switched on, has products, a limit above 0 and a valid season.</summary>
    public static bool Active(EasySeasonLimitSettings s, out HashSet<int> ids, out DateTime start, out DateTime endExclusive)
    {
        ids = null; start = default; endExclusive = default;
        if (s == null || !s.Enabled || s.MaxQuantity <= 0) return false;
        ids = ParseIds(s.ProductIds);
        var a = ParseDay(s.SeasonStart); var b = ParseDay(s.SeasonEnd);
        if (ids.Count == 0 || a == null || b == null || b < a) return false;
        start = a.Value; endExclusive = b.Value.AddDays(1);
        return true;
    }

    /// <summary>True when ordered + in cart would go over the limit.</summary>
    public static bool Over(int max, int alreadyOrdered, int inCart) => inCart > 0 && alreadyOrdered + inCart > max;

    public const string CapDefaultHi = "एक बुकिंग में कुल अधिकतम {0}। कृपया मात्रा कम करें या अलग बुकिंग करें।";
    public const string CapDefaultEn = "Maximum {0} in total per booking. Please reduce the quantity or make a separate booking.";

    /// <summary>The whole-cart cap is active: switched on with a cap above 0. Scope = listed ids, or null = all products.</summary>
    public static bool CapActive(EasyCartCapSettings s, out HashSet<int> ids)
    {
        ids = null;
        if (s == null || !s.Enabled || s.MaxQuantity <= 0) return false;
        var parsed = ParseIds(s.ProductIds);
        ids = parsed.Count > 0 ? parsed : null;
        return true;
    }

    public static string CapMessage(EasyCartCapSettings s, bool hindi, int inCart)
    {
        var custom = hindi ? s.MessageHi.NullEmpty() ?? s.MessageEn.NullEmpty() : s.MessageEn.NullEmpty() ?? s.MessageHi.NullEmpty();
        var text = custom ?? (hindi ? CapDefaultHi : CapDefaultEn);
        try { return string.Format(CultureInfo.InvariantCulture, text, s.MaxQuantity, inCart); }
        catch (FormatException) { return text; }
    }

    public static string Message(EasySeasonLimitSettings s, bool hindi, int alreadyOrdered)
    {
        var custom = hindi ? s.MessageHi.NullEmpty() ?? s.MessageEn.NullEmpty() : s.MessageEn.NullEmpty() ?? s.MessageHi.NullEmpty();
        var text = custom ?? (hindi ? DefaultHi : DefaultEn);
        var season = s.SeasonName.NullEmpty() ?? $"{s.SeasonStart} - {s.SeasonEnd}";
        try { return string.Format(CultureInfo.InvariantCulture, text, s.MaxQuantity, alreadyOrdered, season); }
        catch (FormatException) { return text; }
    }
}

/// <summary>Counts what a buyer (and everyone with the same Kisan ID) already ordered in the season.</summary>
public class SeasonLimitService
{
    private readonly SmartDbContext _db;
    private readonly ISettingFactory _settingFactory;
    private readonly IWorkContext _workContext;
    private readonly IDateTimeHelper _dateTime;
    private readonly IHttpContextAccessor _http;

    public SeasonLimitService(SmartDbContext db, ISettingFactory settingFactory, IWorkContext workContext, IDateTimeHelper dateTime, IHttpContextAccessor http)
    {
        _db = db;
        _settingFactory = settingFactory;
        _workContext = workContext;
        _dateTime = dateTime;
        _http = http;
    }

    public ILogger Logger { get; set; } = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <summary>
    /// Returns the refusal message, or null when allowed. <paramref name="cartQty"/> maps product id to the pieces the cart
    /// would hold after the change. Never throws: a failure only logs and allows (the cart must keep working).
    /// </summary>
    public async Task<string> CheckAsync(Customer customer, int storeId, Func<HashSet<int>, int> cartQty)
    {
        try
        {
            if (customer == null || IsAdminRequest()) return null;
            var s = await _settingFactory.LoadSettingsAsync<EasySeasonLimitSettings>(storeId);
            if (!SeasonRule.Active(s, out var ids, out var startDay, out var endDay)) return null;

            var tz = _dateTime.DefaultStoreTimeZone;
            var startUtc = _dateTime.ConvertToUtcTime(DateTime.SpecifyKind(startDay, DateTimeKind.Unspecified), tz);
            var endUtc = _dateTime.ConvertToUtcTime(DateTime.SpecifyKind(endDay, DateTimeKind.Unspecified), tz);
            var now = DateTime.UtcNow;
            if (now < startUtc || now >= endUtc) return null;

            int inCart = cartQty(ids);
            if (inCart <= 0) return null;

            var kisan = customer.CustomerNumber?.Trim();
            var q = _db.OrderItems.AsNoTracking().Where(i => ids.Contains(i.ProductId)
                && !i.Order.Deleted && i.Order.OrderStatusId != (int)OrderStatus.Cancelled
                && i.Order.CreatedOnUtc >= startUtc && i.Order.CreatedOnUtc < endUtc);
            q = kisan.HasValue()
                ? q.Where(i => i.Order.CustomerId == customer.Id || i.Order.Customer.CustomerNumber == kisan)
                : q.Where(i => i.Order.CustomerId == customer.Id);
            int ordered = await q.SumAsync(i => (int?)i.Quantity) ?? 0;

            if (!SeasonRule.Over(s.MaxQuantity, ordered, inCart)) return null;
            bool hindi = string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
            return SeasonRule.Message(s, hindi, ordered);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Chitrio.Easy season limit check failed; the cart is not blocked.");
            return null;
        }
    }

    /// <summary>
    /// Whole-cart cap per booking. Returns the refusal message, or null when allowed. <paramref name="cartQty"/> gets the
    /// product scope (null = all products) and returns the pieces the cart would hold. Never throws.
    /// </summary>
    public async Task<string> CheckCapAsync(int storeId, Func<HashSet<int>, int> cartQty)
    {
        try
        {
            if (IsAdminRequest()) return null;
            var s = await _settingFactory.LoadSettingsAsync<EasyCartCapSettings>(storeId);
            if (!SeasonRule.CapActive(s, out var ids)) return null;
            int inCart = cartQty(ids);
            if (inCart <= s.MaxQuantity) return null;
            bool hindi = string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
            return SeasonRule.CapMessage(s, hindi, inCart);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Chitrio.Easy cart cap check failed; the cart is not blocked.");
            return null;
        }
    }

    /// <summary>Admin pages (order edit: Admin > order > add product) are the manager override and are never blocked.</summary>
    private bool IsAdminRequest()
    {
        var ctx = _http.HttpContext;
        if (ctx == null) return false;
        var area = ctx.GetRouteData()?.Values["area"] as string;
        return string.Equals(area, "Admin", StringComparison.OrdinalIgnoreCase)
            || ctx.Request.Path.StartsWithSegments("/admin", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Pieces of in-scope products (ids null = all products) in a cart (active shopping-cart lines), optionally with one line replaced.</summary>
    public static int CartQuantity(IEnumerable<OrganizedShoppingCartItem> items, HashSet<int> ids, ShoppingCartItem changed = null)
    {
        int n = 0;
        foreach (var x in items ?? Enumerable.Empty<OrganizedShoppingCartItem>())
        {
            var it = x.Item;
            if (it == null || it.ShoppingCartType != ShoppingCartType.ShoppingCart || !x.Active) continue;
            if (changed != null && (ReferenceEquals(it, changed) || (changed.Id != 0 && it.Id == changed.Id))) continue;
            if (ids == null || ids.Contains(it.ProductId)) n += it.Quantity;
        }
        if (changed != null && changed.ShoppingCartType == ShoppingCartType.ShoppingCart && (ids == null || ids.Contains(changed.ProductId))) n += changed.Quantity;
        return n;
    }
}

/// <summary>
/// Wraps the core cart validator: after the normal checks, add-to-cart and quantity changes (and the per-item
/// re-check at checkout) are refused when they would go over the season limit. Everything else is passed through.
/// </summary>
internal class SeasonLimitCartValidator : IShoppingCartValidator
{
    private readonly IShoppingCartValidator _inner;
    private readonly SeasonLimitService _limit;

    public SeasonLimitCartValidator(IShoppingCartValidator inner, SeasonLimitService limit)
    {
        _inner = inner;
        _limit = limit;
    }

    public async Task<bool> ValidateAddToCartItemAsync(AddToCartContext ctx, ShoppingCartItem cartItem, IEnumerable<OrganizedShoppingCartItem> cartItems)
    {
        var ok = await _inner.ValidateAddToCartItemAsync(ctx, cartItem, cartItems);
        if (ctx == null || cartItem == null || ctx.CartType != ShoppingCartType.ShoppingCart) return ok;
        var customer = ctx.Customer ?? cartItem.Customer;
        var storeId = ctx.StoreId ?? cartItem.StoreId;
        var warn = await _limit.CheckAsync(customer, storeId, ids => SeasonLimitService.CartQuantity(cartItems, ids, cartItem));
        var cap = await _limit.CheckCapAsync(storeId, ids => SeasonLimitService.CartQuantity(cartItems, ids, cartItem));
        if (warn == null && cap == null) return ok;
        if (warn != null && !ctx.Warnings.Contains(warn)) ctx.Warnings.Add(warn);
        if (cap != null && !ctx.Warnings.Contains(cap)) ctx.Warnings.Add(cap);
        return false;
    }

    public Task<bool> ValidateAccessPermissionsAsync(Customer customer, ShoppingCartType cartType, IList<string> warnings)
        => _inner.ValidateAccessPermissionsAsync(customer, cartType, warnings);

    public bool ValidateBundleItem(ProductBundleItem bundleItem, IList<string> warnings)
        => _inner.ValidateBundleItem(bundleItem, warnings);

    public Task<bool> ValidateCartAsync(ShoppingCart cart, IList<string> warnings, bool validateCheckoutAttributes = false, bool validateRequiredProducts = false)
        => _inner.ValidateCartAsync(cart, warnings, validateCheckoutAttributes, validateRequiredProducts);

    public bool ValidateItemsMaximumCartQuantity(ShoppingCartType cartType, int cartItemsCount, IList<string> warnings)
        => _inner.ValidateItemsMaximumCartQuantity(cartType, cartItemsCount, warnings);

    public bool ValidateGiftCardInfo(Product product, ProductVariantAttributeSelection selection, IList<string> warnings)
        => _inner.ValidateGiftCardInfo(product, selection, warnings);

    public Task<bool> ValidateProductAsync(ShoppingCartItem cartItem, IEnumerable<OrganizedShoppingCartItem> cartItems, IList<string> warnings, int? storeId = null, int? quantity = null)
        => _inner.ValidateProductAsync(cartItem, cartItems, warnings, storeId, quantity);

    public Task<bool> ValidateProductAttributesAsync(Product product, ProductVariantAttributeSelection selection, int storeId, IList<string> warnings,
        int quantity = 1, Customer customer = null, ProductBundleItem bundleItem = null, ShoppingCartType cartType = ShoppingCartType.ShoppingCart,
        IEnumerable<OrganizedShoppingCartItem> cartItems = null)
        => _inner.ValidateProductAttributesAsync(product, selection, storeId, warnings, quantity, customer, bundleItem, cartType, cartItems);

    public Task<bool> ValidateRequiredProductsAsync(Product product, IEnumerable<OrganizedShoppingCartItem> cartItems, IList<string> warnings)
        => _inner.ValidateRequiredProductsAsync(product, cartItems, warnings);

    public Task<bool> ValidateRequiredProductsQuantityAsync(ShoppingCartItem cartItem, ShoppingCart cart, IList<string> warnings)
        => _inner.ValidateRequiredProductsQuantityAsync(cartItem, cart, warnings);
}

/// <summary>Cart page, checkout and place-order (ValidateCartAsync): the whole cart against the season limit and the per-booking cap.</summary>
public class SeasonLimitCartConsumer : IConsumer
{
    public async Task HandleEventAsync(ValidatingCartEvent message, SeasonLimitService limit)
    {
        var cart = message.Cart;
        if (cart == null || !cart.HasItems || cart.CartType != ShoppingCartType.ShoppingCart) return;
        var warn = await limit.CheckAsync(cart.Customer, cart.StoreId, ids => SeasonLimitService.CartQuantity(cart.Items, ids));
        if (warn != null && !message.Warnings.Contains(warn)) message.Warnings.Add(warn);
        var cap = await limit.CheckCapAsync(cart.StoreId, ids => SeasonLimitService.CartQuantity(cart.Items, ids));
        if (cap != null && !message.Warnings.Contains(cap)) message.Warnings.Add(cap);
    }
}
