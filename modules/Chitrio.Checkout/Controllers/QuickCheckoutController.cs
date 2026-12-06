using System.Text;
using System.Text.RegularExpressions;
using Chitrio.Checkout.Models;
using Chitrio.Checkout.Services;
using Chitrio.Checkout.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.ComponentModel;
using Smartstore.Core.Checkout.Cart;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Payment;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Common;
using Smartstore.Core.Common.Services;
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
/// One-page checkout: delivery details, delivery + payment + summary on one page.
/// India (the default): phone first, pincode autofill, Hindi + English, exactly as before.
/// Other countries: the form follows the shop's country pack (<see cref="CountryPack"/>) and the shop's own Stripe / PayPal take the money.
/// Places the order through the normal Smartstore workflow, so payment modules (Razorpay, COD, Stripe, PayPal) and order events work unchanged.
/// </summary>
public class QuickCheckoutController : PublicController
{
    public const string RouteName = "ChitrioQuickCheckout";
    const string CodSystemName = "Payments.CashOnDelivery";
    /// <summary>Session mark: the buyer was sent on to the gateway's own payment + confirm steps (those pages may show).</summary>
    public const string HandoffKey = "Chitrio.Checkout.Handoff";
    const string PreparedTotalKey = "Chitrio.Checkout.PreparedTotal";
    const string AutoSubmittedKey = "Chitrio.Checkout.AutoSubmitted";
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
    private readonly CountryPackProvider _packs;
    private readonly ICheckoutStateAccessor _checkoutState;
    private readonly IRoundingHelper _rounding;
    private CountryPack _pack = CountryPack.India;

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
        ShoppingCartSettings cartSettings,
        CountryPackProvider packs,
        ICheckoutStateAccessor checkoutState,
        IRoundingHelper rounding)
    {
        _packs = packs;
        _checkoutState = checkoutState;
        _rounding = rounding;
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

    /// <summary>Shop outside India (country pack applied). False = the classic India checkout.</summary>
    bool Intl => !_pack.IsIndia;
    bool Hi => !Intl && string.Equals(Services.WorkContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
    string L(string en, string hi) => Hi ? hi : en;

    [HttpGet, Route("checkout/fast", Name = RouteName)]
    public async Task<IActionResult> Index()
    {
        _pack = await _packs.GetAsync();
        var cart = await GetCartAsync();
        var gate = await GateAsync(cart, validate: true);
        if (gate != null) return gate;

        var customer = cart.Customer;
        var form = PrefillForm(customer);
        var model = await BuildModelAsync(cart, form, null);
        if (Intl)
        {
            HttpContext.Session.Remove(HandoffKey);
            MarkAutoSubmit(model);
            return View("IndexIntl", model);
        }
        return View(model);
    }

    /// <summary>AJAX: pincode/shipping/payment changed. Saves the choice and returns the delivery, payment and totals block.</summary>
    [HttpPost, Route("checkout/fast/update")]
    public async Task<IActionResult> Update(QuickCheckoutForm form)
    {
        _pack = await _packs.GetAsync();
        var cart = await GetCartAsync();
        if (!cart.HasItems) return Json(new { redirect = Url.RouteUrl("ShoppingCart") });

        var model = await BuildModelAsync(cart, form ?? new(), null);
        if (Intl)
        {
            var intlHtml = await InvokePartialViewAsync("_DynamicIntl", model);
            return Json(new { html = intlHtml, total = model.TotalFormatted, amount = model.Intl.AmountMinor, notReady = model.Intl.ShopNotReady, pay = model.Form.PaymentMethod });
        }
        var html = await InvokePartialViewAsync("_Dynamic", model);
        return Json(new { html, total = model.TotalFormatted });
    }

    /// <summary>
    /// AJAX, shops outside India: checks the form and saves address, delivery and payment choice WITHOUT placing the order.
    /// The card / PayPal step on the page runs after this, so the gateway is only asked for money once the order can really be placed.
    /// </summary>
    [HttpPost, Route("checkout/fast/prepare"), ValidateAntiForgeryToken]
    [SaveChanges<SmartDbContext>(false)]
    public async Task<IActionResult> Prepare(QuickCheckoutForm form)
    {
        _pack = await _packs.GetAsync();
        var cart = await GetCartAsync();
        if (!cart.HasItems) return Json(new { ok = false, redirect = Url.RouteUrl("ShoppingCart") });
        if (!Intl || (!_orderSettings.AnonymousCheckoutAllowed && !cart.Customer.IsRegistered())) return Json(new { ok = false, redirect = Url.RouteUrl(RouteName) });

        form ??= new();
        var errors = await ValidateAsync(form);
        if (errors.Count > 0) return Json(new { ok = false, fieldErrors = errors, errors = Array.Empty<string>() });

        var model = await SaveAsync(cart, form);
        if (model.Intl.ShopNotReady) model.Errors.Add(NotReadyText);
        if (model.Errors.Count > 0 || model.FieldErrors.Count > 0)
        {
            return Json(new { ok = false, fieldErrors = model.FieldErrors, errors = model.Errors });
        }

        HttpContext.Session.SetString(PreparedTotalKey, model.Intl.AmountMinor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Json(new { ok = true, total = model.TotalFormatted, amount = model.Intl.AmountMinor, pay = model.Form.PaymentMethod });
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
        _pack = await _packs.GetAsync();
        var cart = await GetCartAsync();
        var gate = await GateAsync(cart, validate: false);
        if (gate != null) return gate;
        var view = Intl ? "IndexIntl" : nameof(Index);

        form ??= new();
        var errors = await ValidateAsync(form);
        if (errors.Count > 0)
        {
            var bad = await BuildModelAsync(cart, form, errors);
            bad.Comment = customercommenthidden;
            return View(view, bad);
        }

        var model = await SaveAsync(cart, form);
        var pm = model.Payment.PaymentMethods.FirstOrDefault(x => x.Selected);
        if (Intl && model.Intl.ShopNotReady) model.Errors.Add(NotReadyText);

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
                // PayPal: the approval on this page already stored the PayPal order in the session; keep it.
                var keep = Intl && IntlPayments.IsPayPalFamily(pm.PaymentMethodSystemName)
                    && HttpContext.Session.TryGetObject<ProcessPaymentRequest>(CheckoutState.OrderPaymentInfoName, out var existing)
                    && existing?.PayPalOrderId.HasValue() == true;
                if (!keep) HttpContext.Session.TrySetObject(CheckoutState.OrderPaymentInfoName, paymentInfo);
            }
        }

        if (model.Errors.Count > 0 || model.FieldErrors.Count > 0)
        {
            model.Comment = customercommenthidden;
            return View(view, model);
        }

        if (Intl && pm != null && IntlPayments.IsGateway(pm.PaymentMethodSystemName))
        {
            if (!(model.Intl.Inline && form.GatewayDone))
            {
                // Card / PayPal not taken on this page (switched off, or the gateway script did not load in this browser):
                // the gateway module's own payment and confirm steps finish the order. Address and delivery are already saved.
                HttpContext.Session.SetString(HandoffKey, "1");
                return RedirectToAction("PaymentMethod", "Checkout");
            }

            var problem = GatewayProblem(model);
            if (problem != null)
            {
                model.Errors.Add(problem);
                model.Comment = customercommenthidden;
                return View(view, model);
            }
        }

        var result = await _workflow.CompleteAsync(new CheckoutContext(cart, HttpContext, Url));
        if (result.Errors.Length > 0)
        {
            var again = await BuildModelAsync(await GetCartAsync(), form, null);
            again.Errors.AddRange(result.Errors.Select(x => x.ErrorMessage));
            again.Comment = customercommenthidden;
            return View(view, again);
        }

        if (Intl)
        {
            HttpContext.Session.Remove(PreparedTotalKey);
            HttpContext.Session.Remove(AutoSubmittedKey);
        }
        return result.ActionResult ?? RedirectToAction("Completed", "Checkout");
    }

    // ---------------------------------------------------------------------------------------------

    string NotReadyText => "This shop is not ready to take orders online yet. Please contact the shop to place your order.";

    /// <summary>Saves the address on the customer, then the delivery + payment choice (validated against what is really offered).</summary>
    private async Task<QuickCheckoutModel> SaveAsync(ShoppingCart cart, QuickCheckoutForm form)
    {
        var customer = cart.Customer;
        Address address;

        if (Intl)
        {
            var countryId = await GetCountryIdAsync();
            var postal = _pack.HasPostal ? _pack.NormalizePostal(form.Pincode) : null;
            var line1 = form.Address1.Trim();
            var cityName = form.City.Trim();
            var (firstName, lastName) = SplitName(form.FullName);

            address = customer.Addresses.FirstOrDefault(a =>
                a.CountryId == countryId && (a.ZipPostalCode ?? "") == (postal ?? "")
                && string.Equals(a.Address1?.Trim(), line1, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.City?.Trim(), cityName, StringComparison.OrdinalIgnoreCase));
            if (address == null)
            {
                address = new Address { CreatedOnUtc = DateTime.UtcNow };
                customer.Addresses.Add(address);
            }

            address.FirstName = firstName;
            address.LastName = lastName;
            address.Email = form.Email.Trim();
            address.PhoneNumber = _pack.Has("phone") ? _pack.ToE164(form.Phone) : null;
            address.CountryId = countryId > 0 ? countryId : null;
            address.StateProvinceId = form.StateProvinceId is > 0 ? form.StateProvinceId : null;
            address.City = cityName;
            address.Address1 = line1;
            address.Address2 = _pack.Has("line2") ? form.Address2?.Trim().NullEmpty() : null;
            address.ZipPostalCode = postal;
            address.Company = null;
            address.FaxNumber = null;
            form.Pincode = postal;
            await _db.SaveChangesAsync();
        }
        else
        {
            var phone10 = NormalizePhone(form.Phone);
            var (first, last) = SplitName(form.FullName);
            var email = form.Email.HasValue() ? form.Email.Trim()
                : (customer.Email.HasValue() && customer.Email.IsEmail() ? customer.Email : $"{phone10}@noemail.invalid");
            var india = await GetIndiaIdAsync();

            // Reuse the same address when the buyer orders again from this browser/account.
            address = customer.Addresses.FirstOrDefault(a =>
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
        }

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
            model.Errors.Add(Intl
                ? "Delivery is not available for this address. Please check the address or contact the shop."
                : L("Delivery is not available for this pincode. Please check the pincode or contact the shop.",
                    "इस पिनकोड पर डिलीवरी उपलब्ध नहीं है। पिनकोड जांचें या दुकान से संपर्क करें।"));
        }

        var pm = model.Payment.PaymentMethods.FirstOrDefault(x => x.Selected);
        if (model.Payment.PaymentMethods.Count > 0 && pm == null)
        {
            model.FieldErrors["PaymentMethod"] = L("Please choose how you will pay.", "भुगतान का तरीका चुनें।");
        }

        return model;
    }

    /// <summary>Last server check before an order paid by card / PayPal on this page is placed. Null = fine.</summary>
    private string GatewayProblem(QuickCheckoutModel model)
    {
        if (!model.Intl.PaymentAuthorised)
        {
            return "Your payment was not completed. Please try again.";
        }

        var prepared = HttpContext.Session.GetString(PreparedTotalKey);
        if (prepared.HasValue() && prepared != model.Intl.AmountMinor.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            return "Your order changed after the payment was authorised. Please contact the shop before you try again.";
        }

        return null;
    }

    /// <summary>The buyer just came back from a bank / wallet page with a confirmed payment: place the order without another tap (once).</summary>
    private void MarkAutoSubmit(QuickCheckoutModel model)
    {
        if (model.Intl == null || !model.Intl.Inline || !model.Intl.PaymentAuthorised || model.Errors.Count > 0) return;

        var props = _checkoutState.CheckoutState.CustomProperties;
        string id = null;
        if (IntlPayments.IsStripe(model.Form.PaymentMethod) && props.TryGetValue("StripeCheckoutState", out var st) && StateProp<bool>(st, "SubmitForm"))
        {
            id = StateProp<string>(st, "PaymentIntentId");
        }
        else if (IntlPayments.IsPayPal(model.Form.PaymentMethod) && props.TryGetValue("PayPalCheckoutState", out var pp) && StateProp<bool>(pp, "SubmitForm"))
        {
            id = StateProp<string>(pp, "PayPalOrderId");
        }

        if (id.HasValue() && HttpContext.Session.GetString(AutoSubmittedKey) != id)
        {
            HttpContext.Session.SetString(AutoSubmittedKey, id);
            model.Intl.AutoSubmit = true;
        }
    }

    /// <summary>Reads a property of a gateway module's checkout state without a reference to that module.</summary>
    static T StateProp<T>(object state, string name)
    {
        try
        {
            return state?.GetType().GetProperty(name)?.GetValue(state) is T v ? v : default;
        }
        catch
        {
            return default;
        }
    }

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
            form.Phone = Intl ? _pack.FromStored(a.PhoneNumber) : NormalizePhone(a.PhoneNumber);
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
            form.Phone = Intl ? _pack.FromStored(ga.Phone) : NormalizePhone(ga.Phone);
        }

        return form;
    }

    private async Task<Dictionary<string, string>> ValidateAsync(QuickCheckoutForm f)
    {
        if (!Intl) return Validate(f);

        var states = await StatesAsync(await GetCountryIdAsync());
        if (f.StateProvinceId is > 0 && !states.Any(x => x.Id == f.StateProvinceId)) f.StateProvinceId = null;
        return _pack.Validate(f.FullName, f.Email, f.Phone, f.Address1, f.City, f.StateProvinceId, f.Pincode, states.Count > 0);
    }

    private List<(int Id, string Name, string Code)> _states;
    private async Task<List<(int Id, string Name, string Code)>> StatesAsync(int countryId)
        => _states ??= (await _db.StateProvinces.AsNoTracking().Where(x => x.CountryId == countryId && x.Published)
            .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Abbreviation }).ToListAsync())
            .Select(x => (x.Id, x.Name, x.Abbreviation)).ToList();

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
        var india = await GetCountryIdAsync();

        var model = new QuickCheckoutModel
        {
            Pack = _pack,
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

        model.States = await StatesAsync(india);

        // Delivery options for the entered pincode/state (a transient address; nothing is saved here).
        if (cart.IsShippingRequired)
        {
            var probe = new Address
            {
                CountryId = india,
                StateProvinceId = form.StateProvinceId,
                ZipPostalCode = Intl
                    ? (_pack.HasPostal && _pack.PostalValid(form.Pincode) ? _pack.NormalizePostal(form.Pincode) : null)
                    : PincodeService.IsValid(form.Pincode?.Trim()) ? form.Pincode.Trim() : null,
                City = form.City
            };
            if (Intl && probe.CountryId == 0) probe.CountryId = null;
            if (Intl && probe.StateProvinceId is not > 0) probe.StateProvinceId = null;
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
        if (!Intl || _pack.Feature("cod_shield"))
        {
            HttpContext.Items["Chitrio.Checkout.Probe"] = new Dictionary<string, string>
            {
                ["phone"] = NormalizePhone(form.Phone), ["pincode"] = form.Pincode?.Trim(), ["address1"] = form.Address1?.Trim(),
                ["address2"] = form.Address2?.Trim(), ["city"] = form.City?.Trim(),
            };
        }
        HttpContext.Items.Remove("Chitrio.Cod.CartScore");
        HttpContext.Items.Remove("Chitrio.Cod.Blocked");

        // Payment choice first (fees depend on it), then map both lists with the standard mappers.
        var active = (await _paymentService.LoadActivePaymentProvidersAsync(cart, storeId, PaymentMethodType.Standard | PaymentMethodType.Redirection))
            .Where(x => x.Value.DisplayInPaymentMethodList).Select(x => x.Metadata.SystemName).ToList();
        if (Intl)
        {
            // Shops abroad: a gateway without the shop's keys is never offered; cash on delivery follows the country pack.
            model.Intl = await IntlStateAsync(storeId);
            active = active.Where(x => IntlPayments.IsOffered(x, model.Intl.StripeOffered, model.Intl.PayPalOffered, _pack.CodAllowed)).ToList();
            model.Intl.StripeOffered &= active.Any(IntlPayments.IsStripe);
            model.Intl.PayPalOffered &= active.Any(IntlPayments.IsPayPal);
            model.Intl.ShopNotReady = active.Count == 0;
        }
        if ((!Intl || _pack.Feature("cod_shield")) && HttpContext.Items.ContainsKey("Chitrio.Cod.Blocked") && !active.Contains(CodSystemName, StringComparer.OrdinalIgnoreCase))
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
        if (Intl)
        {
            model.Payment.PaymentMethods = model.Payment.PaymentMethods.Where(x => active.Contains(x.PaymentMethodSystemName, StringComparer.OrdinalIgnoreCase)).ToList();
        }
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
        if (Intl)
        {
            // Order on WhatsApp only where the pack keeps it (for example the UAE); the number gets the pack's dial code.
            model.WhatsAppUrl = _pack.Feature("whatsapp_order")
                ? await WhatsAppOrder.BuildCartUrlAsync(_settingService, _settings, model.Cart, model.TotalFormatted, Services.StoreContext.CurrentStore.Name, false, _pack.Dial, "Address:")
                : null;
            model.PincodeLookup = false;

            var currency = Services.WorkContext.WorkingCurrency;
            var payable = total.ConvertedAmount.Total
                ?? Services.CurrencyService.ConvertFromPrimaryCurrency((await _orderCalc.GetShoppingCartSubtotalAsync(cart)).SubtotalWithDiscount.Amount, currency);
            model.Intl.AmountMinor = _rounding.ToSmallestCurrencyUnit(payable);
            model.Intl.CurrencyCode = currency.CurrencyCode;

            var props = _checkoutState.CheckoutState.CustomProperties;
            if (IntlPayments.IsStripe(pay))
            {
                props.TryGetValue("StripeCheckoutState", out var st);
                model.Intl.PaymentAuthorised = StateProp<bool>(st, "IsConfirmed") && StateProp<string>(st, "PaymentIntentId").HasValue()
                    && (form.GatewayDone || StateProp<bool>(st, "SubmitForm"));
            }
            else if (IntlPayments.IsPayPal(pay))
            {
                model.Intl.PaymentAuthorised = props.TryGetValue("PayPalOrderId", out var ppo) && (ppo?.ToString()).HasValue();
            }
        }
        else
        {
            model.WhatsAppUrl = await WhatsAppOrder.BuildCartUrlAsync(_settingService, _settings, model.Cart, model.TotalFormatted, Services.StoreContext.CurrentStore.Name, Hi);
        }

        return model;
    }

    /// <summary>Gateway readiness of a shop outside India. Keys are only tested for "entered or not"; secrets never leave the server.</summary>
    private async Task<IntlCheckout> IntlStateAsync(int storeId)
    {
        async Task<string> S(string key) => (await _settingService.GetSettingByKeyAsync<string>(key, "", storeId, true)).EmptyNull().Trim();

        var stripePublic = await S("StripeSettings.PublicApiKey");
        var stripeReady = stripePublic.HasValue() && (await S("StripeSettings.SecrectApiKey")).HasValue();
        var payPalReady = (await S("PayPalSettings.ClientId")).HasValue() && (await S("PayPalSettings.Secret")).HasValue();

        string apiVersion = null;
        try
        {
            apiVersion = Type.GetType("Smartstore.StripeElements.Services.StripeHelper, Smartstore.Stripe")?.GetProperty("ApiVersion")?.GetValue(null) as string;
        }
        catch { }

        return new IntlCheckout
        {
            Inline = _settings.InlineGatewayPayments,
            StripeOffered = stripeReady,
            StripePublicKey = stripeReady ? stripePublic : null,
            StripeApiVersion = apiVersion,
            StripeCaptureMethod = (await S("StripeSettings.CaptureMethod")).NullEmpty() ?? "automatic",
            PayPalOffered = payPalReady,
            PayPalButtonShape = (await S("PayPalSettings.ButtonShape")).NullEmpty() ?? "rect",
            PayPalButtonColor = (await S("PayPalSettings.ButtonColor")).NullEmpty() ?? "gold",
            PricesIncludeTax = _pack.PricesIncludeTax,
            TaxNote = _pack.PricesIncludeTax ? "Prices include " + (_pack.TaxLabelIncl.HasValue() ? _pack.TaxLabelIncl.Replace("incl.", "").Trim() : "tax") + "." : null,
            UpdateUrl = Url.Content("~/checkout/fast/update"),
            PrepareUrl = Url.Content("~/checkout/fast/prepare"),
            StripeStoreMethodUrl = Url.Action("StorePaymentMethodId", "Stripe", new { area = "" }),
            StripeConfirmUrl = Url.Action("ConfirmOrder", "Stripe", new { area = "" }),
            StripeCompleteUrl = Url.Action("CompletePayment", "Stripe", new { area = "" }),
            PayPalCreateOrderUrl = Url.Action("CreateOrder", "PayPal", new { area = "" }),
            PayPalInitUrl = Url.Action("InitTransaction", "PayPal", new { area = "" })
        };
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

    private int? _countryId;
    /// <summary>The shop's country: India, or the country of the applied pack.</summary>
    private async Task<int> GetCountryIdAsync()
    {
        if (!Intl) return await GetIndiaIdAsync();
        return _countryId ??= await _db.Countries.Where(x => x.TwoLetterIsoCode == _pack.Country).Select(x => x.Id).FirstOrDefaultAsync();
    }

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
