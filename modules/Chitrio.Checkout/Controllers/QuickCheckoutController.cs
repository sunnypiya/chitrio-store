using System.Text;
using System.Text.RegularExpressions;
using Chitrio.Checkout.Models;
using Chitrio.Checkout.Services;
using Chitrio.Checkout.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.ComponentModel;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Common;
using Smartstore.Core.Configuration;
using Smartstore.Core.Content.Topics;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Seo;
using Smartstore.Web.Controllers;
using Smartstore.Web.Models.Cart;
using Smartstore.Web.Models.Checkout;

namespace Chitrio.Checkout.Controllers;

/// <summary>
/// One-page India checkout: phone first, pincode autofill, delivery + payment + summary on one page.
/// Places the order through the normal Smartstore workflow, so payment modules (Razorpay, COD) and order events work unchanged.
/// </summary>
public class QuickCheckoutController : PublicController
{
    public const string RouteName = "ChitrioQuickCheckout";
    const string CodSystemName = "Payments.CashOnDelivery";
    static readonly Regex _mobile = new(@"^[6-9]\d{9}$", RegexOptions.Compiled);

    private readonly SmartDbContext _db;
    private readonly IShoppingCartService _cartService;
    private readonly IShoppingCartValidator _cartValidator;
    private readonly ICheckoutWorkflow _workflow;
    private readonly IShippingService _shippingService;
    private readonly IPaymentService _paymentService;
    private readonly IOrderCalculationService _orderCalc;
    private readonly PincodeService _pincodes;
    private readonly ISettingService _settingService;
    private readonly ChitrioCheckoutSettings _settings;
    private readonly OrderSettings _orderSettings;
    private readonly ShoppingCartSettings _cartSettings;

    public QuickCheckoutController(
        SmartDbContext db,
        IShoppingCartService cartService,
        IShoppingCartValidator cartValidator,
        ICheckoutWorkflow workflow,
        IShippingService shippingService,
        IPaymentService paymentService,
        IOrderCalculationService orderCalc,
        PincodeService pincodes,
        ISettingService settingService,
        ChitrioCheckoutSettings settings,
        OrderSettings orderSettings,
        ShoppingCartSettings cartSettings)
    {
        _db = db;
        _cartService = cartService;
        _cartValidator = cartValidator;
        _workflow = workflow;
        _shippingService = shippingService;
        _paymentService = paymentService;
        _orderCalc = orderCalc;
        _pincodes = pincodes;
        _settingService = settingService;
        _settings = settings;
        _orderSettings = orderSettings;
        _cartSettings = cartSettings;
    }

    bool Hi => string.Equals(Services.WorkContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
    string L(string en, string hi) => Hi ? hi : en;

    [HttpGet, Route("checkout/fast", Name = RouteName)]
    public async Task<IActionResult> Index()
    {
        var cart = await GetCartAsync();
        var gate = await GateAsync(cart, validate: true);
        if (gate != null) return gate;

        var customer = cart.Customer;
        var form = PrefillForm(customer);
        var model = await BuildModelAsync(cart, form, null);
        return View(model);
    }

    /// <summary>AJAX: pincode/shipping/payment changed. Saves the choice and returns the delivery, payment and totals block.</summary>
    [HttpPost, Route("checkout/fast/update")]
    public async Task<IActionResult> Update(QuickCheckoutForm form)
    {
        var cart = await GetCartAsync();
        if (!cart.HasItems) return Json(new { redirect = Url.RouteUrl("ShoppingCart") });

        var model = await BuildModelAsync(cart, form ?? new(), null);
        var html = await InvokePartialViewAsync("_Dynamic", model);
        return Json(new { html, total = model.TotalFormatted });
    }

    [HttpGet, Route("checkout/pincode/{pin}")]
    public async Task<IActionResult> Pincode(string pin)
    {
        var info = await _pincodes.LookupAsync(pin, _settings.PincodeLookupEnabled);
        int? stateId = null;
        if (info.StateCode != null)
        {
            var india = await GetIndiaIdAsync();
            stateId = await _db.StateProvinces.Where(x => x.CountryId == india && x.Abbreviation == info.StateCode)
                .Select(x => (int?)x.Id).FirstOrDefaultAsync();
        }

        Response.Headers.CacheControl = "public, max-age=86400";
        return Json(new { found = info.Found, city = info.City, state = info.State, stateId, areas = info.Areas });
    }

    [HttpPost, Route("checkout/fast"), ValidateAntiForgeryToken]
    [SaveChanges<SmartDbContext>(false)]
    public async Task<IActionResult> Place(QuickCheckoutForm form, string customercommenthidden)
    {
        var cart = await GetCartAsync();
        var gate = await GateAsync(cart, validate: false);
        if (gate != null) return gate;

        form ??= new();
        var errors = Validate(form);
        if (errors.Count > 0)
        {
            var bad = await BuildModelAsync(cart, form, errors);
            bad.Comment = customercommenthidden;
            return View(nameof(Index), bad);
        }

        var customer = cart.Customer;
        var phone10 = NormalizePhone(form.Phone);
        var (first, last) = SplitName(form.FullName);
        var email = form.Email.HasValue() ? form.Email.Trim()
            : (customer.Email.HasValue() && customer.Email.IsEmail() ? customer.Email : $"{phone10}@noemail.invalid");
        var india = await GetIndiaIdAsync();

        // Reuse the same address when the buyer orders again from this browser/account.
        var address = customer.Addresses.FirstOrDefault(a =>
            a.ZipPostalCode == form.Pincode.Trim() && string.Equals(a.Address1?.Trim(), form.Address1.Trim(), StringComparison.OrdinalIgnoreCase)
            && (a.PhoneNumber ?? "").EndsWith(phone10));
        if (address == null)
        {
            address = new Address { CreatedOnUtc = DateTime.UtcNow };
            customer.Addresses.Add(address);
        }

        address.FirstName = first;
        address.LastName = last;
        address.Email = email;
        address.PhoneNumber = "+91" + phone10;
        address.CountryId = india;
        address.StateProvinceId = form.StateProvinceId;
        address.City = form.City.Trim();
        address.Address1 = form.Address1.Trim();
        address.Address2 = form.Address2?.Trim().NullEmpty();
        address.ZipPostalCode = form.Pincode.Trim();
        address.Company = null;
        address.FaxNumber = null;
        await _db.SaveChangesAsync();

        customer.BillingAddress = address;
        customer.ShippingAddress = cart.IsShippingRequired ? address : null;
        await _db.SaveChangesAsync();

        // Delivery + payment choice (validated against what is really offered for this cart and pincode).
        bool askedCod = CodSystemName.EqualsNoCase(form.PaymentMethod);
        var model = await BuildModelAsync(cart, form, null);
        if (askedCod && model.CodNote != null)
        {
            // The shop's COD shield took COD off for this order: never switch the buyer's payment silently.
            model.FieldErrors["PaymentMethod"] = model.CodNote;
        }
        var ga = customer.GenericAttributes;
        if (cart.IsShippingRequired && ga.SelectedShippingOption == null)
        {
            model.Errors.Add(L("Delivery is not available for this pincode. Please check the pincode or contact the shop.",
                "इस पिनकोड पर डिलीवरी उपलब्ध नहीं है। पिनकोड जांचें या दुकान से संपर्क करें।"));
        }

        var pm = model.Payment.PaymentMethods.FirstOrDefault(x => x.Selected);
        if (model.Payment.PaymentMethods.Count > 0 && pm == null)
        {
            model.FieldErrors["PaymentMethod"] = L("Please choose how you will pay.", "भुगतान का तरीका चुनें।");
        }

        if (pm != null)
        {
            var provider = await _paymentService.LoadPaymentProviderBySystemNameAsync(pm.PaymentMethodSystemName, true, cart.StoreId);
            var validation = provider != null ? await provider.Value.ValidatePaymentDataAsync(Request.Form) : null;
            if (provider == null || !validation.IsValid)
            {
                model.Errors.AddRange(validation?.Errors.Select(e => e.ErrorMessage) ?? [L("This payment option is not available right now.", "यह भुगतान विकल्प अभी उपलब्ध नहीं है।")]);
            }
            else
            {
                var paymentInfo = await provider.Value.GetPaymentInfoAsync(Request.Form);
                HttpContext.Session.TrySetObject(CheckoutState.OrderPaymentInfoName, paymentInfo);
            }
        }

        if (model.Errors.Count > 0 || model.FieldErrors.Count > 0)
        {
            model.Comment = customercommenthidden;
            return View(nameof(Index), model);
        }

        var result = await _workflow.CompleteAsync(new CheckoutContext(cart, HttpContext, Url));
        if (result.Errors.Length > 0)
        {
            var again = await BuildModelAsync(await GetCartAsync(), form, null);
            again.Errors.AddRange(result.Errors.Select(x => x.ErrorMessage));
            again.Comment = customercommenthidden;
            return View(nameof(Index), again);
        }

        return result.ActionResult ?? RedirectToAction("Completed", "Checkout");
    }

    // ---------------------------------------------------------------------------------------------

    private async Task<ShoppingCart> GetCartAsync()
        => await _cartService.GetCartAsync(storeId: Services.StoreContext.CurrentStore.Id);

    private async Task<IActionResult> GateAsync(ShoppingCart cart, bool validate)
    {
        if (!cart.HasItems) return RedirectToRoute("ShoppingCart");
        if (!_orderSettings.AnonymousCheckoutAllowed && !cart.Customer.IsRegistered()) return ChallengeOrForbid();

        if (validate)
        {
            var warnings = new List<string>();
            if (!await _cartValidator.ValidateCartAsync(cart, warnings, true))
            {
                warnings.Take(3).Each(x => NotifyWarning(x));
                return RedirectToRoute("ShoppingCart");
            }
        }

        return null;
    }

    private QuickCheckoutForm PrefillForm(Customer customer)
    {
        var a = customer.ShippingAddress ?? customer.BillingAddress ?? customer.Addresses.OrderByDescending(x => x.Id).FirstOrDefault();
        var ga = customer.GenericAttributes;
        var form = new QuickCheckoutForm
        {
            Email = customer.Email.HasValue() && customer.Email.IsEmail() && !customer.Email.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase) ? customer.Email : null,
            PaymentMethod = ga.PreferredPaymentMethod,
            ShippingOption = ga.PreferredShippingOption is { } so ? $"{so.ShippingMethodId}___{so.ShippingRateComputationMethodSystemName}" : null
        };

        if (a != null)
        {
            form.Phone = NormalizePhone(a.PhoneNumber);
            form.FullName = string.Join(' ', new[] { a.FirstName, a.LastName }.Where(x => x.HasValue()));
            form.Pincode = a.ZipPostalCode;
            form.Address1 = a.Address1;
            form.Address2 = a.Address2;
            form.City = a.City;
            form.StateProvinceId = a.StateProvinceId;
            if (a.Email.HasValue() && !a.Email.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase)) form.Email ??= a.Email;
        }
        else if (customer.IsRegistered())
        {
            form.FullName = customer.FullName.NullEmpty();
            form.Phone = NormalizePhone(ga.Phone);
        }

        return form;
    }

    private Dictionary<string, string> Validate(QuickCheckoutForm f)
    {
        var e = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!_mobile.IsMatch(NormalizePhone(f.Phone) ?? "")) e["Phone"] = L("Enter a 10-digit mobile number.", "10 अंकों का मोबाइल नंबर डालें।");
        if (f.FullName.IsEmpty() || f.FullName.Trim().Length < 2) e["FullName"] = L("Enter your name.", "अपना नाम डालें।");
        if (!PincodeService.IsValid(f.Pincode?.Trim())) e["Pincode"] = L("Enter a 6-digit pincode.", "6 अंकों का पिनकोड डालें।");
        if (f.Address1.IsEmpty() || f.Address1.Trim().Length < 3) e["Address1"] = L("Enter house number and street.", "मकान नंबर और गली/मोहल्ला डालें।");
        if (f.City.IsEmpty()) e["City"] = L("Enter your city.", "शहर का नाम डालें।");
        if (f.StateProvinceId.GetValueOrDefault() == 0) e["StateProvinceId"] = L("Choose your state.", "राज्य चुनें।");
        if (f.Email.HasValue() && !f.Email.Trim().IsEmail()) e["Email"] = L("This email does not look right. You can leave it empty.", "ईमेल सही नहीं लग रहा। चाहें तो खाली छोड़ दें।");
        return e;
    }

    private async Task<QuickCheckoutModel> BuildModelAsync(ShoppingCart cart, QuickCheckoutForm form, Dictionary<string, string> errors)
    {
        var customer = cart.Customer;
        var ga = customer.GenericAttributes;
        var storeId = cart.StoreId;
        var india = await GetIndiaIdAsync();

        var model = new QuickCheckoutModel
        {
            Form = form,
            Hi = Hi,
            IsGuest = !customer.IsRegistered(),
            LoginUrl = Url.RouteUrl("Login", new { returnUrl = Url.RouteUrl(RouteName) }),
            CartUrl = Url.RouteUrl("ShoppingCart"),
            ShippingRequired = cart.IsShippingRequired,
            ShowCommentBox = _cartSettings.ShowCommentBox,
            PincodeLookup = true
        };
        if (errors != null) foreach (var kv in errors) model.FieldErrors[kv.Key] = kv.Value;

        model.States = (await _db.StateProvinces.AsNoTracking().Where(x => x.CountryId == india && x.Published)
            .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Abbreviation }).ToListAsync())
            .Select(x => (x.Id, x.Name, x.Abbreviation)).ToList();

        // Delivery options for the entered pincode/state (a transient address; nothing is saved here).
        if (cart.IsShippingRequired)
        {
            var probe = new Address
            {
                CountryId = india,
                StateProvinceId = form.StateProvinceId,
                ZipPostalCode = PincodeService.IsValid(form.Pincode?.Trim()) ? form.Pincode.Trim() : null,
                City = form.City
            };
            if (probe.CountryId.HasValue) probe.Country = await _db.Countries.FindByIdAsync(probe.CountryId.Value, false);
            if (probe.StateProvinceId.HasValue) probe.StateProvince = await _db.StateProvinces.FindByIdAsync(probe.StateProvinceId.Value, false);

            var response = await _shippingService.GetShippingOptionsAsync(cart, probe, storeId: storeId);
            var options = response.ShippingOptions ?? [];
            ShippingOption chosen = null;
            var parts = form.ShippingOption.SplitSafe("___").ToArray();
            if (parts.Length == 2)
            {
                chosen = options.FirstOrDefault(x => x.ShippingMethodId == parts[0].ToInt() && x.ShippingRateComputationMethodSystemName.EqualsNoCase(parts[1]));
            }
            chosen ??= options.OrderBy(x => x.DisplayOrder).FirstOrDefault();

            ga.OfferedShippingOptions = options;
            ga.SelectedShippingOption = chosen;
            if (chosen != null) ga.PreferredShippingOption = chosen;
            form.ShippingOption = chosen != null ? $"{chosen.ShippingMethodId}___{chosen.ShippingRateComputationMethodSystemName}" : null;
        }
        else
        {
            ga.SelectedShippingOption = null;
            ga.OfferedShippingOptions = null;
        }

        // What the buyer typed, for the COD shield (Chitrio.Commerce payment filter) to judge THIS order before it is placed.
        HttpContext.Items["Chitrio.Checkout.Probe"] = new Dictionary<string, string>
        {
            ["phone"] = NormalizePhone(form.Phone), ["pincode"] = form.Pincode?.Trim(), ["address1"] = form.Address1?.Trim(),
            ["address2"] = form.Address2?.Trim(), ["city"] = form.City?.Trim(),
        };
        HttpContext.Items.Remove("Chitrio.Cod.CartScore");
        HttpContext.Items.Remove("Chitrio.Cod.Blocked");

        // Payment choice first (fees depend on it), then map both lists with the standard mappers.
        var active = (await _paymentService.LoadActivePaymentProvidersAsync(cart, storeId, PaymentMethodType.Standard | PaymentMethodType.Redirection))
            .Where(x => x.Value.DisplayInPaymentMethodList).Select(x => x.Metadata.SystemName).ToList();
        if (HttpContext.Items.ContainsKey("Chitrio.Cod.Blocked") && !active.Contains(CodSystemName, StringComparer.OrdinalIgnoreCase))
        {
            model.CodNote = L("Cash on Delivery is not available for this order. Please pay online (UPI, card or net banking).",
                "इस ऑर्डर पर कैश ऑन डिलीवरी उपलब्ध नहीं है। कृपया ऑनलाइन भुगतान करें (UPI, कार्ड या नेट बैंकिंग)।");
        }
        var pay = active.FirstOrDefault(x => x.EqualsNoCase(form.PaymentMethod))
            ?? active.FirstOrDefault(x => x.EqualsNoCase(ga.PreferredPaymentMethod))
            ?? active.FirstOrDefault();
        ga.SelectedPaymentMethod = pay;
        form.PaymentMethod = pay;
        await ga.SaveChangesAsync();

        var ctx = new CheckoutContext(cart, HttpContext, Url);
        if (cart.IsShippingRequired)
        {
            model.Shipping = await MapperFactory.MapAsync<CheckoutContext, CheckoutShippingMethodModel>(ctx);
        }
        model.Payment = await MapperFactory.MapAsync<CheckoutContext, CheckoutPaymentMethodModel>(ctx);
        foreach (var p in model.Payment.PaymentMethods) p.Selected = p.PaymentMethodSystemName.EqualsNoCase(pay);

        model.Cart = await cart.MapAsync(isEditable: false, prepareEstimateShippingIfEnabled: false, setEstimateShippingDefaultAddress: false);
        model.ItemCount = cart.Items.Sum(x => x.Item.Quantity);

        var total = await _orderCalc.GetShoppingCartTotalAsync(cart);
        if (total.Total.HasValue)
        {
            model.TotalFormatted = Services.CurrencyService.ConvertFromPrimaryCurrency(total.Total.Value.Amount, Services.WorkContext.WorkingCurrency).ToString();
        }

        model.TermsUrl = await TopicUrlAsync("ConditionsOfUse");
        model.RefundUrl = await TopicUrlAsync("ShippingInfo");
        model.WhatsAppUrl = await WhatsAppOrder.BuildCartUrlAsync(_settingService, _settings, model.Cart, model.TotalFormatted, Services.StoreContext.CurrentStore.Name, Hi);

        return model;
    }

    private async Task<string> TopicUrlAsync(string systemName)
    {
        var topic = await _db.Topics.AsNoTracking().FirstOrDefaultAsync(x => x.SystemName == systemName && x.IsPublished);
        if (topic == null) return null;
        var slug = await topic.GetActiveSlugAsync();
        return slug.HasValue() ? Url.RouteUrl("Topic", new { SeName = slug }) : null;
    }

    private int? _indiaId;
    private async Task<int> GetIndiaIdAsync()
        => _indiaId ??= await _db.Countries.Where(x => x.TwoLetterIsoCode == "IN").Select(x => x.Id).FirstOrDefaultAsync();

    public static string NormalizePhone(string raw)
    {
        if (raw.IsEmpty()) return null;
        var d = new string(raw.Where(char.IsDigit).ToArray());
        if (d.Length == 12 && d.StartsWith("91")) d = d[2..];
        else if (d.Length == 11 && d.StartsWith('0')) d = d[1..];
        return d;
    }

    static (string First, string Last) SplitName(string full)
    {
        var parts = Regex.Split(full.Trim(), @"\s+");
        return parts.Length == 1 ? (parts[0], null) : (parts[0], string.Join(' ', parts.Skip(1)));
    }
}
