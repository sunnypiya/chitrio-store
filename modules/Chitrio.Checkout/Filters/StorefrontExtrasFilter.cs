using System.Net;
using Chitrio.Checkout.Models;
using Chitrio.Checkout.Services;
using Chitrio.Checkout.Settings;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Smartstore.Core;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Common;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Common.Configuration;
using Smartstore.Core.Configuration;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Stores;
using Smartstore.Core.Widgets;
using Smartstore.Web.Models.Cart;
using Smartstore.Web.Models.Catalog;

namespace Chitrio.Checkout.Filters;

/// <summary>
/// Product page: "Order on WhatsApp" + share button + preload of the main picture.
/// Cart page: "Order on WhatsApp" with the whole cart typed in. Footer: shop phone and FSSAI licence.
/// </summary>
public class StorefrontExtrasFilter : IAsyncActionFilter
{
    private readonly ChitrioCheckoutSettings _settings;
    private readonly IWidgetProvider _widgets;
    private readonly ISettingService _settingService;
    private readonly IWorkContext _workContext;
    private readonly IStoreContext _storeContext;
    private readonly Lazy<IShoppingCartService> _cartService;
    private readonly Lazy<IOrderCalculationService> _orderCalc;
    private readonly CompanyInformationSettings _company;
    private readonly Lazy<Smartstore.Core.Common.Services.ICurrencyService> _currency;
    private readonly CountryPackProvider _packs;

    public StorefrontExtrasFilter(
        ChitrioCheckoutSettings settings,
        IWidgetProvider widgets,
        ISettingService settingService,
        IWorkContext workContext,
        IStoreContext storeContext,
        Lazy<IShoppingCartService> cartService,
        Lazy<IOrderCalculationService> orderCalc,
        Lazy<Smartstore.Core.Common.Services.ICurrencyService> currency,
        CompanyInformationSettings company,
        CountryPackProvider packs)
    {
        _packs = packs;
        _settings = settings;
        _widgets = widgets;
        _settingService = settingService;
        _workContext = workContext;
        _storeContext = storeContext;
        _cartService = cartService;
        _orderCalc = orderCalc;
        _currency = currency;
        _company = company;
    }

    bool Hi => string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();
        if (executed.Exception != null || executed.Result is not ViewResult view) return;

        var controller = context.RouteData.Values["controller"] as string;
        var action = context.RouteData.Values["action"] as string;
        var storeName = _storeContext.CurrentStore.Name;

        // Shops outside India: Order on WhatsApp only where the country pack keeps it, no India licence line in the footer.
        var pack = await _packs.GetAsync();
        var waOn = pack.Feature("whatsapp_order");
        var dial = pack.IsIndia ? null : pack.Dial;
        var addressLine = pack.IsIndia ? null : "Address:";

        if ("Product".EqualsNoCase(controller) && "ProductDetails".EqualsNoCase(action) && view.Model is ProductDetailsModel pd)
        {
            var url = context.HttpContext.Request.GetEncodedUrl().Split('?')[0];
            var price = pd.Price?.FinalPrice is { } fp && fp != decimal.Zero ? fp.ToString() : null;
            var wa = pd.IsAvailable && waOn ? await WhatsAppOrder.BuildProductUrlAsync(_settingService, _settings, pd.Name, price, url, storeName, Hi, dial, addressLine) : null;

            if (wa != null || _settings.ShareButtonEnabled)
            {
                _widgets.RegisterWidget("productdetail_offer_after", new PartialViewWidget("_ProductActions", new ProductActionsModel
                {
                    Hi = Hi,
                    WhatsAppUrl = wa,
                    ShareEnabled = _settings.ShareButtonEnabled,
                    ShareUrl = url,
                    ShareTitle = WhatsAppOrder.CleanStoreName(storeName) + ": " + pd.Name,
                    ShareText = pd.Name + (price != null ? " " + price : "")
                }, "Chitrio.Checkout"));
            }

            if (_settings.PreloadMainImage)
            {
                var g = pd.MediaGalleryModel;
                var file = g?.Files?.Count > 0 ? g.Files[Math.Clamp(g.GalleryStartIndex, 0, g.Files.Count - 1)] : null;
                if (file != null && file.MediaType == MediaType.Image)
                {
                    var src = WebUtility.HtmlEncode(file.GetUrl(g.ImageSize));
                    _widgets.RegisterHtml("head", new HtmlString($"<link rel=\"preload\" as=\"image\" href=\"{src}\" fetchpriority=\"high\" />"));
                }
            }
        }
        else if ("ShoppingCart".EqualsNoCase(controller) && "Cart".EqualsNoCase(action) && view.Model is ShoppingCartModel cm && cm.Items.Any())
        {
            var cart = await _cartService.Value.GetCartAsync(storeId: _storeContext.CurrentStore.Id);
            Money? sub = cart.HasItems ? (await _orderCalc.Value.GetShoppingCartSubtotalAsync(cart)).SubtotalWithDiscount : null;
            var subText = sub.HasValue ? _currency.Value.ConvertFromPrimaryCurrency(sub.Value.Amount, _workContext.WorkingCurrency).ToString() : null;
            var wa = waOn ? await WhatsAppOrder.BuildCartUrlAsync(_settingService, _settings, cm, subText, storeName, Hi, dial, addressLine) : null;
            if (wa != null)
            {
                _widgets.RegisterWidget("order_summary_buttons_after", new PartialViewWidget("_CartWhatsApp", new ProductActionsModel { Hi = Hi, WhatsAppUrl = wa }, "Chitrio.Checkout"));
            }
        }

        // Trust line in the footer (only what the shop has filled in).
        var parts = new List<string>();
        var phone = _settings.ShopPhone.NullEmpty();
        if (phone != null)
        {
            var tel = new string(phone.Where(c => char.IsDigit(c) || c == '+').ToArray());
            parts.Add($"{(Hi ? "फ़ोन" : "Phone")}: <a href=\"tel:{WebUtility.HtmlEncode(tel)}\">{WebUtility.HtmlEncode(phone)}</a>");
        }
        if (pack.IsIndia && _settings.FssaiNumber.HasValue()) parts.Add($"FSSAI Lic. No. {WebUtility.HtmlEncode(_settings.FssaiNumber)}");
        if (parts.Count > 0)
        {
            _widgets.RegisterHtml("footer_bottom", new HtmlString(
                $"<div class=\"ch-trustline\"><div class=\"container\">{string.Join("<span class=\"mx-2\">|</span>", parts)}</div></div>"));
        }
    }
}
