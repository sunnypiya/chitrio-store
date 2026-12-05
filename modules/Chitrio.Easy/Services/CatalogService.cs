using System.IO;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Attributes;
using Smartstore.Core.Catalog.Categories;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Data;
using Smartstore.Core.Localization;
using Smartstore.Core.Seo;

namespace Chitrio.Easy.Services;

/// <summary>
/// Catalog work for the owner app, on top of Smartstore's own entities only:
/// options = ProductAttribute + ProductVariantAttribute(+Values), variants = ProductVariantAttributeCombination
/// (own SKU, barcode, stock, price, photo), stock = ManageStock / ManageStockByAttributes, so the core
/// decrements on order and restores on cancel by itself.
/// </summary>
public class CatalogService
{
    public const string DraftKey = "ChitrioDraft";

    private readonly SmartDbContext _db;
    private readonly IMediaService _media;
    private readonly IUrlService _urlService;
    private readonly ILocalizedEntityService _localized;
    private readonly IProductTagService _tags;

    public CatalogService(SmartDbContext db, IMediaService media, IUrlService urlService, ILocalizedEntityService localized, IProductTagService tags)
    {
        _db = db;
        _media = media;
        _urlService = urlService;
        _localized = localized;
        _tags = tags;
    }

    // ------------------------------------------------------------------------------------------ options + variants --

    public sealed class OptionDef
    {
        public string Name { get; set; }
        public List<(string Value, string Hex)> Values { get; set; } = new();
    }

    public sealed class VariantRow
    {
        public int Id { get; set; }
        public string Label { get; set; }
        public List<string> Values { get; set; } = new();
        public int Stock { get; set; }
        public decimal? Price { get; set; }
        public string Sku { get; set; }
        public string Barcode { get; set; }
        public bool Active { get; set; }
        public int PhotoId { get; set; }
        public string Key { get; set; }
        /// <summary>No count kept: always available (AllowOutOfStockOrders).</summary>
        public bool Always { get; set; }
    }

    /// <summary>Current options of a product (only Easy-manageable list types), in display order.</summary>
    public async Task<List<ProductVariantAttribute>> OptionsAsync(int productId, bool tracked = false)
    {
        var q = _db.ProductVariantAttributes.Include(x => x.ProductAttribute).Include(x => x.ProductVariantAttributeValues).Where(x => x.ProductId == productId);
        if (!tracked) q = q.AsNoTracking();
        var list = await q.OrderBy(x => x.DisplayOrder).ToListAsync();
        return list.Where(x => x.IsListTypeAttribute()).ToList();
    }

    private static string Key(IEnumerable<(int Attr, int Val)> pairs) => string.Join("|", pairs.OrderBy(x => x.Attr).Select(x => $"{x.Attr}:{x.Val}"));

    private static List<(int Attr, int Val)> Pairs(ProductVariantAttributeCombination c)
        => c.AttributeSelection.AttributesMap.SelectMany(kv => kv.Value.Select(v => (kv.Key, Convert.ToInt32(v)))).ToList();

    /// <summary>Variants of a product with readable labels ("M / Red").</summary>
    public async Task<List<VariantRow>> VariantsAsync(int productId)
    {
        var opts = await OptionsAsync(productId);
        var valueName = opts.SelectMany(o => o.ProductVariantAttributeValues).ToDictionary(v => v.Id, v => v.Name);
        var order = opts.Select((o, i) => (o.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var valueOrder = opts.SelectMany(o => o.ProductVariantAttributeValues).ToDictionary(v => v.Id, v => v.DisplayOrder);
        var combos = await _db.ProductVariantAttributeCombinations.AsNoTracking().Where(c => c.ProductId == productId).ToListAsync();
        var rows = new List<VariantRow>();
        foreach (var c in combos)
        {
            var pairs = Pairs(c).Where(p => order.ContainsKey(p.Attr)).OrderBy(p => order[p.Attr]).ToList();
            if (pairs.Count == 0) continue;
            var values = pairs.Select(p => valueName.TryGetValue(p.Val, out var n) ? n : "?").ToList();
            rows.Add(new VariantRow
            {
                Id = c.Id, Values = values, Label = string.Join(" / ", values), Stock = c.StockQuantity, Price = c.Price,
                Sku = c.Sku, Barcode = c.Gtin, Active = c.IsActive, Always = c.AllowOutOfStockOrders, PhotoId = c.GetAssignedMediaIds().FirstOrDefault(), Key = Key(pairs),
            });
            rows[^1].Values = values;
        }
        // Sort by option order then value order.
        return rows.OrderBy(r => string.Join(",", r.Key.Split('|').Select(k => k.Split(':')).OrderBy(k => order.GetValueOrDefault(int.Parse(k[0])))
            .Select(k => valueOrder.GetValueOrDefault(int.Parse(k[1])).ToString("D5")))).ToList();
    }

    private async Task<ProductAttribute> AttributeAsync(string name)
    {
        var n = name.Trim().Truncate(100);
        var a = await _db.ProductAttributes.FirstOrDefaultAsync(x => x.Name == n);
        // Common spellings share one attribute so storefront filters stay together.
        if (a == null && n.Equals("Color", StringComparison.OrdinalIgnoreCase)) a = await _db.ProductAttributes.FirstOrDefaultAsync(x => x.Name == "Colour");
        if (a == null && n.Equals("Colour", StringComparison.OrdinalIgnoreCase)) a = await _db.ProductAttributes.FirstOrDefaultAsync(x => x.Name == "Color");
        if (a == null)
        {
            a = new ProductAttribute { Name = n, AllowFiltering = true, DisplayOrder = 10 };
            _db.ProductAttributes.Add(a);
            await _db.SaveChangesAsync();
        }
        return a;
    }

    /// <summary>
    /// Makes the product's options match <paramref name="wanted"/> without losing stock:
    /// new values add new variants (stock 0), removed values remove only their variants, a new option
    /// extends existing variants with its first value (their stock stays).
    /// Returns (added, removed) variant counts.
    /// </summary>
    public async Task<(int Added, int Removed)> SetOptionsAsync(Product product, List<OptionDef> wanted, string baseSku)
    {
        wanted = wanted.Where(o => o.Name.HasValue() && o.Values.Count > 0).Take(3).ToList();
        var current = await OptionsAsync(product.Id, tracked: true);
        int removed = 0;

        // 1. Options removed completely.
        var wantedNames = wanted.Select(w => w.Name.Trim().ToLowerInvariant()).ToHashSet();
        var dropOptions = current.Where(c => !wantedNames.Contains(c.ProductAttribute.Name.ToLowerInvariant())
            && !(wantedNames.Contains("colour") && c.ProductAttribute.Name.Equals("Color", StringComparison.OrdinalIgnoreCase))
            && !(wantedNames.Contains("color") && c.ProductAttribute.Name.Equals("Colour", StringComparison.OrdinalIgnoreCase))).ToList();

        var combos = await _db.ProductVariantAttributeCombinations.Where(c => c.ProductId == product.Id).ToListAsync();
        foreach (var opt in dropOptions)
        {
            // Variants that only differ by this option merge into one; stock is added up.
            var groups = combos.GroupBy(c => Key(Pairs(c).Where(p => p.Attr != opt.Id))).ToList();
            foreach (var g in groups)
            {
                var keep = g.First();
                keep.StockQuantity = g.Sum(x => x.StockQuantity);
                var sel = new ProductVariantAttributeSelection(string.Empty);
                foreach (var p in Pairs(keep).Where(p => p.Attr != opt.Id)) sel.AddAttribute(p.Attr, new object[] { p.Val });
                keep.RawAttributes = sel.AsJson();
                foreach (var x in g.Skip(1)) { _db.ProductVariantAttributeCombinations.Remove(x); combos.Remove(x); removed++; }
            }
            _db.ProductVariantAttributes.Remove(opt);
            current.Remove(opt);
        }
        await _db.SaveChangesAsync();
        combos = combos.Where(c => Pairs(c).Count > 0).ToList();
        foreach (var empty in await _db.ProductVariantAttributeCombinations.Where(c => c.ProductId == product.Id).ToListAsync())
        {
            if (Pairs(empty).Count == 0) { _db.ProductVariantAttributeCombinations.Remove(empty); }
        }

        // 2. Add/update options and values.
        int order = 0;
        var optionsWithNew = new List<(ProductVariantAttribute Pva, bool IsNew)>();
        foreach (var w in wanted)
        {
            var attr = await AttributeAsync(w.Name);
            var pva = current.FirstOrDefault(c => c.ProductAttributeId == attr.Id);
            bool isNew = pva == null;
            if (isNew)
            {
                pva = new ProductVariantAttribute
                {
                    ProductId = product.Id, ProductAttributeId = attr.Id, IsRequired = true,
                    AttributeControlType = AttributeControlType.Boxes, DisplayOrder = order,
                };
                _db.ProductVariantAttributes.Add(pva);
                await _db.SaveChangesAsync();
            }
            pva.DisplayOrder = order++;

            var wantedVals = w.Values.Select(v => v.Value.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var existing = (pva.ProductVariantAttributeValues ?? new List<ProductVariantAttributeValue>()).ToList();
            foreach (var gone in existing.Where(e => !wantedVals.Contains(e.Name, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                foreach (var c in combos.Where(c => Pairs(c).Any(p => p.Attr == pva.Id && p.Val == gone.Id)).ToList())
                {
                    _db.ProductVariantAttributeCombinations.Remove(c);
                    combos.Remove(c);
                    removed++;
                }
                _db.ProductVariantAttributeValues.Remove(gone);
            }
            int vi = 0;
            foreach (var v in wantedVals.Select((x, i) => (x, i)).OrderBy(t => CatalogCore.ValueRank(w.Name, t.x, t.i)))
            {
                var hex = w.Values.FirstOrDefault(x => x.Value.Trim().Equals(v.x, StringComparison.OrdinalIgnoreCase)).Hex;
                var val = existing.FirstOrDefault(e => e.Name.Equals(v.x, StringComparison.OrdinalIgnoreCase));
                if (val == null)
                {
                    val = new ProductVariantAttributeValue { ProductVariantAttributeId = pva.Id, Name = v.x.Truncate(400) };
                    _db.ProductVariantAttributeValues.Add(val);
                }
                val.DisplayOrder = vi++;
                if (hex.HasValue()) val.Color = hex;
                else if (w.Name.Equals(CatalogCore.OptColour, StringComparison.OrdinalIgnoreCase) || w.Name.Equals("Color", StringComparison.OrdinalIgnoreCase))
                    val.Color = CatalogCore.ColourHex(v.x) ?? val.Color;
            }
            await _db.SaveChangesAsync();
            optionsWithNew.Add((pva, isNew && combos.Count > 0));
        }

        // 3. New option on a product that already had variants: extend each variant with the first value.
        foreach (var (pva, _) in optionsWithNew.Where(x => x.IsNew))
        {
            var first = await _db.ProductVariantAttributeValues.Where(v => v.ProductVariantAttributeId == pva.Id).OrderBy(v => v.DisplayOrder).FirstAsync();
            foreach (var c in combos)
            {
                var sel = new ProductVariantAttributeSelection(string.Empty);
                foreach (var p in Pairs(c)) sel.AddAttribute(p.Attr, new object[] { p.Val });
                sel.AddAttribute(pva.Id, new object[] { first.Id });
                c.RawAttributes = sel.AsJson();
            }
        }
        await _db.SaveChangesAsync();

        // 4. Create the missing combinations (existing ones keep stock, price, SKU, photo).
        var opts = await OptionsAsync(product.Id);
        int added = 0;
        if (opts.Count > 0 && opts.All(o => o.ProductVariantAttributeValues.Count > 0))
        {
            var have = (await _db.ProductVariantAttributeCombinations.AsNoTracking().Where(c => c.ProductId == product.Id).ToListAsync())
                .Select(c => Key(Pairs(c))).ToHashSet();
            IEnumerable<List<(int Attr, int Val, string Name)>> all = new[] { new List<(int, int, string)>() };
            foreach (var o in opts)
            {
                var vals = o.ProductVariantAttributeValues.OrderBy(v => v.DisplayOrder).ToList();
                all = all.SelectMany(prefix => vals.Select(v => prefix.Append((o.Id, v.Id, v.Name)).ToList())).ToList();
            }
            var usedSkus = (await _db.ProductVariantAttributeCombinations.AsNoTracking().Where(c => c.Sku != null).Select(c => c.Sku).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var combo in all)
            {
                var k = Key(combo.Select(x => (x.Attr, x.Val)));
                if (have.Contains(k)) continue;
                var sel = new ProductVariantAttributeSelection(string.Empty);
                foreach (var x in combo) sel.AddAttribute(x.Attr, new object[] { x.Val });
                var sku = CatalogCore.MakeSku(baseSku.NullEmpty() ?? product.Name, combo.Select(x => x.Name), product.Id);
                var s = sku; int n = 2;
                while (usedSkus.Contains(s)) s = sku + "-" + n++;
                usedSkus.Add(s);
                _db.ProductVariantAttributeCombinations.Add(new ProductVariantAttributeCombination
                {
                    ProductId = product.Id, RawAttributes = sel.AsJson(), StockQuantity = 0, AllowOutOfStockOrders = false, IsActive = true, Sku = s,
                });
                added++;
            }
        }
        await _db.SaveChangesAsync();
        await RefreshVariantProductAsync(product);
        return (added, removed);
    }

    /// <summary>Puts the product into "stock per variant" mode (or back to plain) and keeps the total in Product.StockQuantity.</summary>
    public async Task RefreshVariantProductAsync(Product product)
    {
        var combos = await _db.ProductVariantAttributeCombinations.AsNoTracking().Where(c => c.ProductId == product.Id).Select(c => new { c.StockQuantity, c.IsActive }).ToListAsync();
        if (combos.Count > 0)
        {
            product.ManageInventoryMethod = ManageInventoryMethod.ManageStockByAttributes;
            product.AttributeChoiceBehaviour = AttributeChoiceBehaviour.GrayOutUnavailable;
            product.BackorderMode = BackorderMode.NoBackorders;
            product.DisplayStockAvailability = true;
            product.StockQuantity = combos.Where(c => c.IsActive).Sum(c => Math.Max(0, c.StockQuantity));
            // A variant product keeps its own Published flag: sold-out sizes are greyed out on the product page.
        }
        else if (product.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes)
        {
            product.ManageInventoryMethod = ManageInventoryMethod.ManageStock;
        }
        product.UpdatedOnUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------------------------------ stock --

    public sealed record StockInfo(int ProductId, int Variants, int Total, bool Low, bool Out, bool Tracked);

    /// <summary>Stock picture for a list of products, variant-aware. <paramref name="thr"/> = low stock alert level.</summary>
    public async Task<Dictionary<int, StockInfo>> StockAsync(IList<int> ids, int thr)
    {
        var result = new Dictionary<int, StockInfo>();
        if (ids.Count == 0) return result;
        var prods = await _db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.ManageInventoryMethodId, p.StockQuantity }).ToListAsync();
        var combos = await _db.ProductVariantAttributeCombinations.AsNoTracking().Where(c => ids.Contains(c.ProductId) && c.IsActive)
            .Select(c => new { c.ProductId, c.StockQuantity, c.AllowOutOfStockOrders }).ToListAsync();
        var byProduct = combos.ToLookup(c => c.ProductId);
        foreach (var p in prods)
        {
            if (p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStockByAttributes)
            {
                var cs = byProduct[p.Id].ToList();
                var counted = cs.Where(c => !c.AllowOutOfStockOrders).ToList();
                int total = counted.Sum(c => Math.Max(0, c.StockQuantity));
                bool anyAlways = cs.Any(c => c.AllowOutOfStockOrders);
                bool low = counted.Any(c => c.StockQuantity > 0 && c.StockQuantity <= thr) || (counted.Any(c => c.StockQuantity <= 0) && (total > 0 || anyAlways));
                result[p.Id] = new StockInfo(p.Id, cs.Count, total, low, cs.Count > 0 && total <= 0 && !anyAlways, counted.Count > 0);
            }
            else if (p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStock)
            {
                result[p.Id] = new StockInfo(p.Id, 0, p.StockQuantity, p.StockQuantity > 0 && p.StockQuantity <= thr, p.StockQuantity <= 0, true);
            }
            else
            {
                result[p.Id] = new StockInfo(p.Id, 0, 0, false, false, false);
            }
        }
        return result;
    }

    /// <summary>Low-stock lines for the home card and the 9 pm summary: "Kurta (M / Red)", qty.</summary>
    public async Task<List<(string Name, int Qty)>> LowStockLinesAsync(int thr, int take)
    {
        var plain = await _db.Products.AsNoTracking()
            .Where(p => !p.Deleted && p.Published && p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStock && p.StockQuantity > 0 && p.StockQuantity <= thr)
            .OrderBy(p => p.StockQuantity).Select(p => new { p.Name, p.StockQuantity }).Take(take).ToListAsync();
        var lines = plain.Select(x => (x.Name, x.StockQuantity)).ToList();

        var combos = await _db.ProductVariantAttributeCombinations.AsNoTracking()
            .Where(c => c.IsActive && !c.AllowOutOfStockOrders && c.StockQuantity > 0 && c.StockQuantity <= thr && !c.Product.Deleted && c.Product.Published
                && c.Product.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStockByAttributes)
            .OrderBy(c => c.StockQuantity).Take(take).Select(c => new { c.ProductId, c.Id, c.StockQuantity, c.Product.Name }).ToListAsync();
        foreach (var pid in combos.Select(c => c.ProductId).Distinct())
        {
            var labels = (await VariantsAsync(pid)).ToDictionary(v => v.Id, v => v.Label);
            foreach (var c in combos.Where(c => c.ProductId == pid))
                lines.Add(($"{c.Name} ({labels.GetValueOrDefault(c.Id)})", c.StockQuantity));
        }
        return lines.OrderBy(x => x.Item2).Take(take).ToList();
    }

    public async Task<int> OutOfStockCountAsync()
    {
        int plain = await _db.Products.CountAsync(p => !p.Deleted && p.Published && p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStock && p.StockQuantity <= 0);
        int variant = await _db.Products.CountAsync(p => !p.Deleted && p.Published && p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStockByAttributes
            && !_db.ProductVariantAttributeCombinations.Any(c => c.ProductId == p.Id && c.IsActive && (c.StockQuantity > 0 || c.AllowOutOfStockOrders)));
        return plain + variant;
    }

    /// <summary>
    /// Changes stock of a product or one variant. mode "add" (delta, can be negative) or "set". Never below 0.
    /// Returns (old, new) or null when the product does not count stock per variant/piece.
    /// </summary>
    public async Task<(int Old, int New)?> ChangeStockAsync(Product p, ProductVariantAttributeCombination combo, string mode, int amount, bool autoHide)
    {
        if (combo != null)
        {
            int old = combo.StockQuantity;
            combo.StockQuantity = Math.Max(0, mode == "set" ? amount : old + amount);
            await _db.SaveChangesAsync();
            await RefreshVariantProductAsync(p);
            if (autoHide) AutoHide(p);
            await _db.SaveChangesAsync();
            return (old, combo.StockQuantity);
        }
        int before = p.ManageInventoryMethod == ManageInventoryMethod.ManageStock ? p.StockQuantity : 0;
        if (p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes) return null;
        p.ManageInventoryMethod = ManageInventoryMethod.ManageStock;
        p.BackorderMode = BackorderMode.NoBackorders;
        p.DisplayStockAvailability = true;
        p.MinStockQuantity = 0;
        p.StockQuantity = Math.Max(0, mode == "set" ? amount : before + amount);
        p.UpdatedOnUtc = DateTime.UtcNow;
        if (autoHide) AutoHide(p);
        await _db.SaveChangesAsync();
        return (before, p.StockQuantity);
    }

    /// <summary>
    /// "Hide when sold out": the core unpublishes on the last sale (LowStockActivity.Unpublish, min 0) and we publish again
    /// when stock comes back. Variant products stay visible with the sold-out sizes greyed out.
    /// </summary>
    public static void AutoHide(Product p)
    {
        if (p.ManageInventoryMethod != ManageInventoryMethod.ManageStock) return;
        // Only products that were hidden BY STOCK come back by themselves (owner-hidden ones have LowStockActivity.Nothing).
        bool wasAuto = p.LowStockActivity == LowStockActivity.Unpublish;
        p.LowStockActivity = LowStockActivity.Unpublish;
        p.MinStockQuantity = 0;
        if (p.StockQuantity <= 0) p.Published = false;
        else if (!p.Published && wasAuto) p.Published = true;
    }

    // ------------------------------------------------------------------------------------------ matching --

    public sealed class Match
    {
        public Product Product { get; set; }
        public ProductVariantAttributeCombination Combo { get; set; }
        public string By { get; set; } // sku | barcode | name
    }

    /// <summary>Finds an existing product (and variant) by SKU, then barcode, then normalized name.</summary>
    public async Task<Match> FindAsync(string sku, string barcode, string name, int exceptId = 0)
    {
        var s = CatalogCore.NormCode(sku);
        if (s.Length > 0)
        {
            var c = await _db.ProductVariantAttributeCombinations.Include(x => x.Product).FirstOrDefaultAsync(x => x.Sku == s && !x.Product.Deleted && x.ProductId != exceptId);
            if (c != null) return new Match { Product = c.Product, Combo = c, By = "sku" };
            var p = await _db.Products.FirstOrDefaultAsync(x => x.Sku == s && !x.Deleted && x.Id != exceptId);
            if (p != null) return new Match { Product = p, By = "sku" };
        }
        var b = CatalogCore.NormCode(barcode);
        if (b.Length > 0)
        {
            var c = await _db.ProductVariantAttributeCombinations.Include(x => x.Product).FirstOrDefaultAsync(x => x.Gtin == b && !x.Product.Deleted && x.ProductId != exceptId);
            if (c != null) return new Match { Product = c.Product, Combo = c, By = "barcode" };
            var p = await _db.Products.FirstOrDefaultAsync(x => x.Gtin == b && !x.Deleted && x.Id != exceptId);
            if (p != null) return new Match { Product = p, By = "barcode" };
        }
        var n = CatalogCore.NormName(name);
        if (n.Length > 1)
        {
            var p = await FindByNameAsync(n, exceptId);
            if (p != null) return new Match { Product = p, By = "name" };
        }
        return null;
    }

    private List<(int Id, string Norm)> _nameIndex;

    /// <summary>Name lookup over all live products (normalized). Built once per request.</summary>
    public async Task<Product> FindByNameAsync(string normName, int exceptId = 0)
    {
        _nameIndex ??= (await _db.Products.AsNoTracking().Where(p => !p.Deleted && p.Visibility != ProductVisibility.Hidden)
            .Select(p => new { p.Id, p.Name }).ToListAsync()).Select(x => (x.Id, CatalogCore.NormName(x.Name))).ToList();
        var hit = _nameIndex.FirstOrDefault(x => x.Norm == normName && x.Id != exceptId);
        if (hit.Id == 0) return null;
        return await _db.Products.FirstOrDefaultAsync(p => p.Id == hit.Id);
    }

    public void ForgetNames() => _nameIndex = null;

    /// <summary>The variant of <paramref name="p"/> whose values equal <paramref name="values"/> (case-insensitive), or null.</summary>
    public async Task<ProductVariantAttributeCombination> FindVariantAsync(Product p, IEnumerable<string> values)
    {
        var want = values.Select(v => v.Trim().ToLowerInvariant()).OrderBy(x => x).ToList();
        if (want.Count == 0) return null;
        var rows = await VariantsAsync(p.Id);
        var row = rows.FirstOrDefault(r => r.Values.Select(v => v.ToLowerInvariant()).OrderBy(x => x).SequenceEqual(want));
        return row == null ? null : await _db.ProductVariantAttributeCombinations.FirstOrDefaultAsync(c => c.Id == row.Id);
    }

    // ------------------------------------------------------------------------------------------ create / photos / categories --

    public async Task<int> DefaultTaxCategoryAsync()
        => await _db.Products.AsNoTracking().Where(p => !p.Deleted && p.TaxCategoryId > 0)
            .GroupBy(p => p.TaxCategoryId).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefaultAsync();

    public async Task<Product> NewProductAsync(string name, decimal price, bool published)
    {
        var p = new Product
        {
            Name = name.Truncate(400),
            ProductType = ProductType.SimpleProduct,
            Visibility = ProductVisibility.Full,
            IsShippingEnabled = true,
            OrderMinimumQuantity = 1,
            OrderMaximumQuantity = 100,
            AllowCustomerReviews = true,
            TaxCategoryId = await DefaultTaxCategoryAsync(),
            Price = Math.Round(price, 2),
            Published = published,
            CreatedOnUtc = DateTime.UtcNow,
            UpdatedOnUtc = DateTime.UtcNow,
        };
        _db.Products.Add(p);
        await _db.SaveChangesAsync();
        await _urlService.SaveSlugAsync(p, p.Name, true);
        _nameIndex?.Add((p.Id, CatalogCore.NormName(p.Name)));
        return p;
    }

    public async Task<int> CategoryIdAsync(string name)
    {
        if (name.IsEmpty()) return 0;
        // "Home & Kitchen > Cookware" -> the last part is the shop's category.
        var n = name.Split('>').Last().Trim().Truncate(100);
        if (n.Length == 0) return 0;
        var all = await _db.Categories.Where(c => !c.Deleted).Select(c => new { c.Id, c.Name }).ToListAsync();
        var hit = all.FirstOrDefault(c => CatalogCore.NormName(c.Name) == CatalogCore.NormName(n));
        if (hit != null) return hit.Id;
        var cat = new Category { Name = n, Published = true, ShowOnHomePage = true, DisplayOrder = 100, CreatedOnUtc = DateTime.UtcNow, UpdatedOnUtc = DateTime.UtcNow };
        _db.Categories.Add(cat);
        await _db.SaveChangesAsync();
        await _urlService.SaveSlugAsync(cat, n, true);
        return cat.Id;
    }

    /// <summary>Easy mode keeps one main category: replaces the first one, keeps extra ones from the full admin.</summary>
    public async Task SetMainCategoryAsync(int productId, int catId)
    {
        if (catId <= 0) return;
        var existing = await _db.ProductCategories.Where(x => x.ProductId == productId).ToListAsync();
        if (existing.Any(x => x.CategoryId == catId)) return;
        var main = existing.OrderBy(x => x.DisplayOrder).FirstOrDefault();
        if (main != null) _db.ProductCategories.Remove(main);
        _db.ProductCategories.Add(new ProductCategory { ProductId = productId, CategoryId = catId, DisplayOrder = 1 });
        await _db.SaveChangesAsync();
    }

    /// <summary>Saves a photo into the product gallery (first = main photo when asked). Returns the media file id.</summary>
    public async Task<int> AddPhotoAsync(Product p, Stream s, string contentType, bool makeMain)
    {
        var ext = (contentType ?? "").ToLowerInvariant() switch
        {
            "image/png" => "png",
            "image/webp" => "webp",
            "image/gif" => "gif",
            _ => "jpg"
        };
        var fileSlug = SlugUtility.Slugify(p.Name).NullEmpty() ?? "product";
        var file = await _media.SaveFileAsync($"catalog/{fileSlug.Truncate(60)}.{ext}", s, false, DuplicateFileHandling.Rename);
        var links = await _db.ProductMediaFiles.Where(x => x.ProductId == p.Id).ToListAsync();
        if (makeMain || p.MainPictureId == null)
        {
            links.Each(x => x.DisplayOrder += 1);
            _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = p.Id, MediaFileId = file.Id, DisplayOrder = 1 });
            p.MainPictureId = file.Id;
        }
        else
        {
            _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = p.Id, MediaFileId = file.Id, DisplayOrder = links.Count + 1 });
        }
        await _db.SaveChangesAsync();
        // A category without a picture borrows the first product photo.
        var catId = await _db.ProductCategories.Where(x => x.ProductId == p.Id).OrderBy(x => x.DisplayOrder).Select(x => x.CategoryId).FirstOrDefaultAsync();
        if (catId > 0)
        {
            var cat = await _db.Categories.FindAsync(catId);
            if (cat != null && cat.MediaFileId == null) { cat.MediaFileId = file.Id; await _db.SaveChangesAsync(); }
        }
        return file.Id;
    }

    public async Task SetHindiAsync(Product p, string nameHi, string descHi)
    {
        var hiId = await _db.Languages.AsNoTracking().Where(l => l.Published && l.LanguageCulture.StartsWith("hi")).Select(l => (int?)l.Id).FirstOrDefaultAsync();
        if (!hiId.HasValue) return;
        if (nameHi != null) await _localized.ApplyLocalizedValueAsync(p, x => x.Name, nameHi, hiId.Value);
        if (descHi != null) await _localized.ApplyLocalizedValueAsync(p, x => x.ShortDescription, descHi, hiId.Value);
        await _db.SaveChangesAsync();
    }

    public Task SetTagsAsync(Product p, IEnumerable<string> tags) => _tags.UpdateProductTagsAsync(p, tags.Where(t => t.HasValue()).Select(t => t.Trim().Truncate(100)).Distinct().Take(10));

    /// <summary>GST slab: the shop's tax category whose name carries the rate ("GST 5%"), or 0.</summary>
    public async Task<int> TaxCategoryForRateAsync(decimal rate)
    {
        var cats = await _db.TaxCategories.AsNoTracking().Select(t => new { t.Id, t.Name }).ToListAsync();
        var want = rate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var hit = cats.FirstOrDefault(c => System.Text.RegularExpressions.Regex.IsMatch(c.Name ?? "", $@"(?<![\d.]){System.Text.RegularExpressions.Regex.Escape(want)}\s*%"));
        if (hit == null && rate == 0) hit = cats.FirstOrDefault(c => (c.Name ?? "").Contains("exempt", StringComparison.OrdinalIgnoreCase) || (c.Name ?? "").Contains("nil", StringComparison.OrdinalIgnoreCase));
        return hit?.Id ?? 0;
    }
}
