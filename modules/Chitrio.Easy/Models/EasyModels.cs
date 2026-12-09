using Chitrio.Easy.Services;

namespace Chitrio.Easy.Models;

public class EasyPage
{
    public string Lang { get; set; } = EasyText.Hindi;
    public string ShopName { get; set; }
    public string ShopUrl { get; set; }
    public string Tab { get; set; }
    public string Title { get; set; }
    public string Flash { get; set; }
    public string FlashTone { get; set; } = "ok";
    public bool StoreClosed { get; set; }
    public bool CanFullAdmin { get; set; }
    /// <summary>What this person may do (role permissions); pages hide buttons they cannot use.</summary>
    public EasyCan Can { get; set; } = EasyCan.All;
    public int Waiting { get; set; }
    // ---- country gate (international build). India shops: defaults, nothing changes.
    public PackGate Gate { get; set; } = PackGate.India;
    /// <summary>Formats an amount in the shop's own currency (null = India rupee format).</summary>
    public Func<decimal, string> MoneyFn { get; set; }
    /// <summary>Short currency word for field labels: "Rs" in India, the currency code abroad.</summary>
    public string CurrencyLabel { get; set; } = "Rs";
    public int UtcOffsetMinutes { get; set; } = 330;
    /// <summary>Owner pages of the shop's country (tax, shipping, email); empty in India or when the pages are not installed.</summary>
    public List<(string Url, string Text)> CountryLinks { get; set; } = new();
    public string Money(decimal v) => MoneyFn != null ? MoneyFn(v) : EasyOrderFlow.Money(v);
    public string Money(decimal? v) => v.HasValue ? Money(v.Value) : "";
    public string T(string key) => EasyText.T(Lang, key, Gate, CurrencyLabel);
    public string T(string key, params object[] args) => string.Format(EasyText.T(Lang, key, Gate, CurrencyLabel), args);
}

public class OrderCard
{
    public int Id { get; set; }
    public string Number { get; set; }
    public string Buyer { get; set; }
    public string City { get; set; }
    public string Phone { get; set; }
    public int ItemCount { get; set; }
    public string ItemsLine { get; set; }
    public string Thumb { get; set; }
    public decimal Total { get; set; }
    public bool Cod { get; set; }
    public bool IsPaid { get; set; }
    public string StatusKey { get; set; }
    public string Tone { get; set; }
    public EasyStep Next { get; set; }
    public string Ago { get; set; }
}

public class HomeModel : EasyPage
{
    public EasyDay Day { get; set; }
    public List<OrderCard> Todo { get; set; } = new();
    public int ProductCount { get; set; }
    public bool AiReady { get; set; }
}

public class OrdersModel : EasyPage
{
    public string Filter { get; set; } = "new";
    public Dictionary<string, int> Counts { get; set; } = new();
    public List<OrderCard> Orders { get; set; } = new();
}

public class OrderLine
{
    public string Name { get; set; }
    public int Qty { get; set; }
    public decimal Price { get; set; }
    public string Thumb { get; set; }
    public string Attributes { get; set; }
}

public class OrderDetailModel : EasyPage
{
    public OrderCard Card { get; set; }
    public List<OrderLine> Lines { get; set; } = new();
    public string AddressLines { get; set; }
    public string PaymentLine { get; set; }
    public string BuyerNote { get; set; }
    public bool CanCancel { get; set; }
    public string WaText { get; set; }
    public string Created { get; set; }
}

public class ProductRow
{
    public int Id { get; set; }
    public string Name { get; set; }
    public decimal Price { get; set; }
    public decimal ComparePrice { get; set; }
    public string Thumb { get; set; }
    public bool Published { get; set; }
    public bool Out { get; set; }
    public int? Qty { get; set; }
    public bool Low { get; set; }
    public int Variants { get; set; }
}

public class ProductsModel : EasyPage
{
    public string Q { get; set; }
    public string Filter { get; set; } = "all";
    public List<ProductRow> Products { get; set; } = new();
    public Dictionary<string, int> Counts { get; set; } = new();
    public bool More { get; set; }
    public int Page { get; set; } = 1;
    public bool Select { get; set; }
    public int Drafts { get; set; }
    public string Undo { get; set; }
}

public class ProductEditModel : EasyPage
{
    public int Id { get; set; }
    public string Name { get; set; }
    public string NameHi { get; set; }
    public decimal? Price { get; set; }
    public decimal? ComparePrice { get; set; }
    public int CategoryId { get; set; }
    public string NewCategory { get; set; }
    public string StockMode { get; set; } = "always";
    public int? StockQty { get; set; }
    public string Desc { get; set; }
    public string DescHi { get; set; }
    public bool Published { get; set; } = true;
    public string PhotoUrl { get; set; }
    public string PublicUrl { get; set; }
    public bool HasHindi { get; set; }
    public bool AiReady { get; set; }
    public string AiInfoUrl { get; set; }
    public string AiPhotoUrl { get; set; }
    public List<(int Id, string Name)> Categories { get; set; } = new();
    public List<string> Errors { get; set; } = new();

    // catalog power pack
    public string Sku { get; set; }
    public string Barcode { get; set; }
    public string Hsn { get; set; }
    public int TaxCategoryId { get; set; }
    public List<(int Id, string Name)> TaxCategories { get; set; } = new();
    public bool PricesIncludeTax { get; set; } = true;
    public string Tags { get; set; }
    public int VariantCount { get; set; }
    public int VariantStock { get; set; }
    public string VariantSummary { get; set; }
    public int PhotoCount { get; set; }
    /// <summary>Set when a new product looks like one already in the shop.</summary>
    public int DupId { get; set; }
    public string DupName { get; set; }
    public int? DupStock { get; set; }
    public string DupBy { get; set; }
    public bool AllowDuplicate { get; set; }
    public int MergeInto { get; set; }
    public bool GoVariants { get; set; }
}

public class ShopModel : EasyPage
{
    public string Name { get; set; }
    public string Phone { get; set; }
    public string WhatsApp { get; set; }
    public string OwnerWhatsApp { get; set; }
    public bool DailySummary { get; set; }
    public string Announcement { get; set; }
    public bool Open { get; set; } = true;
    public int Products { get; set; }
    public int TotalOrders { get; set; }
    public List<string> Errors { get; set; } = new();
}

public class OrderCardView
{
    public OrderCardView(EasyPage page, OrderCard card, string back) { Page = page; Card = card; Back = back; }
    public EasyPage Page { get; }
    public OrderCard Card { get; }
    public string Back { get; }
}
