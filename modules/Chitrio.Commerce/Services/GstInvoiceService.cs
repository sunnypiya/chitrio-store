using Chitrio.Commerce.Core;
using Chitrio.Commerce.Settings;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Common.Configuration;
using Smartstore.Core.Configuration;
using Smartstore.Core.Data;

namespace Chitrio.Commerce.Services;

public class GstInvoiceModel
{
    public Order Order { get; set; }
    public GstInvoiceResult Result { get; set; }
    public string Title { get; set; }
    public string Number { get; set; }
    public DateTime DateIst { get; set; }
    public string ShopName { get; set; }
    public string ShopAddress { get; set; }
    public string ShopGstin { get; set; }
    public string ShopStateName { get; set; }
    public string ShopStateCode { get; set; }
    public string Fssai { get; set; }
    public string BuyerName { get; set; }
    public string BuyerAddress { get; set; }
    public string BuyerPhone { get; set; }
    public string BuyerGstin { get; set; }
    public string PlaceOfSupply { get; set; }
    public string PaymentMethod { get; set; }
    public string Footer { get; set; }
    public bool IsBillOfSupply => Result.DocType == GstDocType.BillOfSupply;
}

public class GstInvoiceService
{
    public const string InvoiceNoKey = "Chitrio.Gst.InvoiceNo";
    public const string InvoiceDateKey = "Chitrio.Gst.InvoiceDateUtc";
    public const string BuyerGstinKey = "Chitrio.Gst.BuyerGstin";

    private readonly SmartDbContext _db;
    private readonly ISettingFactory _settingFactory;
    private readonly ISettingService _settingService;

    public GstInvoiceService(SmartDbContext db, ISettingFactory settingFactory, ISettingService settingService)
    {
        _db = db;
        _settingFactory = settingFactory;
        _settingService = settingService;
    }

    public async Task<Order> LoadOrderAsync(int orderId = 0, Guid? guid = null)
    {
        var q = _db.Orders
            .Include(x => x.OrderItems).ThenInclude(x => x.Product).ThenInclude(x => x.ProductCategories).ThenInclude(x => x.Category)
            .Include(x => x.BillingAddress).ThenInclude(x => x.StateProvince)
            .Include(x => x.ShippingAddress).ThenInclude(x => x.StateProvince)
            .AsSplitQuery();
        return guid.HasValue
            ? await q.FirstOrDefaultAsync(x => x.OrderGuid == guid.Value && !x.Deleted)
            : await q.FirstOrDefaultAsync(x => x.Id == orderId && !x.Deleted);
    }

    /// <summary>Builds the invoice. Assigns the next number of the financial-year series the first time (persisted on the order).</summary>
    public async Task<GstInvoiceModel> BuildAsync(Order order, string paymentMethodName, string shopNameFallback)
    {
        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var company = await _settingFactory.LoadSettingsAsync<CompanyInformationSettings>(order.StoreId);
        var docType = s.DocType;

        var shopGstin = Gstin.Normalize(s.Gstin);
        var shopState = (Gstin.IsValid(shopGstin) ? Gstin.StateCode(shopGstin) : null) ?? GstStates.CodeFromAbbr(s.InvoiceStateAbbr);

        var shipTo = order.ShippingAddress ?? order.BillingAddress;
        var posCode = GstStates.CodeFromAbbr(shipTo?.StateProvince?.Abbreviation) ?? GstStates.CodeFromAbbr(shipTo?.StateProvince?.Name)
            ?? GstStates.CodeFromAbbr(Pincode.StateAbbrGuess(shipTo?.ZipPostalCode)) ?? shopState;

        var hsnMap = HsnResolver.ParseMap(s.HsnByCategory);
        var inputs = new List<GstLineInput>();
        foreach (var item in order.OrderItems.OrderBy(x => x.Id))
        {
            var cats = item.Product?.ProductCategories?.OrderBy(pc => pc.DisplayOrder)
                .SelectMany(pc => new[] { pc.Category?.Name, pc.CategoryId.ToString() }) ?? Enumerable.Empty<string>();
            inputs.Add(new GstLineInput
            {
                Description = item.Product?.Name ?? "Item",
                Hsn = HsnResolver.Resolve(item.Product?.CustomsTariffNumber, cats, hsnMap, s.DefaultHsn),
                Quantity = item.Quantity,
                Unit = "NOS",
                TaxableValue = item.PriceExclTax,
                GrossValue = item.PriceInclTax,
                RatePercent = item.TaxRate
            });
        }
        if (order.OrderShippingInclTax > 0)
            inputs.Add(new GstLineInput { Description = "Delivery charges", Hsn = s.ShippingSac, TaxableValue = order.OrderShippingExclTax, GrossValue = order.OrderShippingInclTax, RatePercent = order.OrderShippingTaxRate, IsCharge = true });
        if (order.PaymentMethodAdditionalFeeInclTax > 0)
            inputs.Add(new GstLineInput { Description = "Payment / COD charges", Hsn = "999799", TaxableValue = order.PaymentMethodAdditionalFeeExclTax, GrossValue = order.PaymentMethodAdditionalFeeInclTax, RatePercent = order.PaymentMethodAdditionalFeeTaxRate, IsCharge = true });

        // OrderDiscount is stored incl. tax when prices include tax (Smartstore stores the customer-facing amount).
        var result = GstCalculator.Compute(inputs, docType, shopState, posCode, order.OrderDiscount, order.OrderTotal);

        var (number, dateUtc) = await EnsureNumberAsync(order, s, docType);
        var buyerGstin = Gstin.Normalize(order.GenericAttributes.Get<string>(BuyerGstinKey).NullEmpty() ?? order.VatNumber);

        return new GstInvoiceModel
        {
            Order = order,
            Result = result,
            Title = docType == GstDocType.TaxInvoice ? "Tax Invoice" : "Bill of Supply",
            Number = number,
            DateIst = FinancialYear.ToIst(dateUtc),
            ShopName = s.LegalName.NullEmpty() ?? company.CompanyName.NullEmpty() ?? shopNameFallback,
            ShopAddress = s.InvoiceAddress.NullEmpty() ?? string.Join(", ", new[] { company.Street, company.Street2, company.City, company.ZipCode }.Where(x => x.HasValue())),
            ShopGstin = s.GstRegistered && Gstin.IsValid(shopGstin) ? shopGstin : null,
            ShopStateCode = shopState,
            ShopStateName = GstStates.NameFromCode(shopState ?? ""),
            Fssai = s.FssaiNumber,
            BuyerName = string.Join(" ", new[] { shipTo?.Company, shipTo?.FirstName, shipTo?.LastName }.Where(x => x.HasValue())),
            BuyerAddress = shipTo == null ? null : string.Join(", ", new[] { shipTo.Address1, shipTo.Address2, shipTo.City, shipTo.StateProvince?.Name, shipTo.ZipPostalCode }.Where(x => x.HasValue())),
            BuyerPhone = shipTo?.PhoneNumber,
            BuyerGstin = Gstin.IsValid(buyerGstin) ? buyerGstin : null,
            PlaceOfSupply = posCode == null ? null : $"{GstStates.NameFromCode(posCode)} ({posCode})",
            PaymentMethod = paymentMethodName,
            Footer = s.InvoiceFooter
        };
    }

    /// <summary>Issues the bill / tax invoice number when the order is placed (numbers follow order sequence, not first view).</summary>
    public async Task<string> IssueNumberAsync(Order order)
    {
        var s = await _settingFactory.LoadSettingsAsync<CommerceSettings>(order.StoreId);
        var (number, _) = await EnsureNumberAsync(order, s, s.DocType);
        return number;
    }

    async Task<(string Number, DateTime DateUtc)> EnsureNumberAsync(Order order, CommerceSettings s, GstDocType docType)
    {
        var existing = order.GenericAttributes.Get<string>(InvoiceNoKey);
        var existingDate = order.GenericAttributes.Get<DateTime?>(InvoiceDateKey);
        if (existing.HasValue() && existingDate.HasValue) return (existing, existingDate.Value);

        var nowUtc = DateTime.UtcNow;
        var prefix = (docType == GstDocType.TaxInvoice ? s.InvoicePrefix : s.BillOfSupplyPrefix).NullEmpty() ?? (docType == GstDocType.TaxInvoice ? "INV" : "BOS");
        var fy = FinancialYear.Of(FinancialYear.ToIst(nowUtc));
        var key = $"CommerceSettings.InvoiceSeq.{prefix.Replace("/", "-")}.{fy}";
        var seq = await _settingService.GetSettingByKeyAsync(key, 0, order.StoreId) + 1;
        await _settingService.ApplySettingAsync(key, seq, order.StoreId);
        await _db.SaveChangesAsync();

        var number = FinancialYear.InvoiceNumber(prefix, FinancialYear.ToIst(nowUtc), seq);
        order.GenericAttributes.Set(InvoiceNoKey, number);
        order.GenericAttributes.Set(InvoiceDateKey, (DateTime?)nowUtc);
        _db.OrderNotes.Add(order, $"{(docType == GstDocType.TaxInvoice ? "Tax invoice" : "Bill of supply")} {number} issued.");
        await _db.SaveChangesAsync();
        return (number, nowUtc);
    }
}
