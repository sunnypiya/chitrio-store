using System.IO;
using System.Text.Json;
using Chitrio.Storefront.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Categories;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Seo;
using Smartstore.Web.Controllers;

namespace Chitrio.Storefront.Controllers;

/// <summary>One-time demo data seeder. Requires the SeedToken setting; the token is cleared after a successful run.</summary>
public class DemoSeedController : SmartController
{
    private readonly SmartDbContext _db;
    private readonly IMediaService _media;
    private readonly IUrlService _urlService;

    public DemoSeedController(SmartDbContext db, IMediaService media, IUrlService urlService)
    {
        _db = db;
        _media = media;
        _urlService = urlService;
    }

    record Item(string slug, string name, string cat, decimal price, decimal? old, string weight, string desc,
        string cat2 = null, string[] sizes = null, decimal? wkg = null, string sizeNote = null, string care = null);

    /// <summary>Optional store.json of a demo set: where the photos are, category order, and the shop texts of that set.</summary>
    record SetMeta(string photos = null, string[] categories = null, string[] taxCategory = null, string vertical = null,
        string heroImage = null, string heroMobileImage = null, string heroLink = null, string heroTitle = null, string heroSubtitle = null,
        string heroCta = null, string announcement = null, string demoNotice = null);

    /// <summary>Folder of a demo set under wwwroot/demo. Unknown names fall back to "sweets" (as before).</summary>
    static string SetFolder(string set) => set switch { "fashion" => "fashion", "boutique-us" => "boutique-us", _ => "sweets" };

    static string DemoRoot => Path.Combine(AppContext.BaseDirectory, "Modules", "Chitrio.Storefront", "wwwroot", "demo");

    static async Task<SetMeta> MetaAsync(string dir)
    {
        var path = Path.Combine(dir, "store.json");
        return System.IO.File.Exists(path) ? JsonSerializer.Deserialize<SetMeta>(await System.IO.File.ReadAllTextAsync(path)) : null;
    }

    /// <summary>Product weight in the store's base weight unit from kilograms (kg, lb, oz or g).</summary>
    async Task<decimal> WeightAsync(decimal kg)
    {
        var baseId = (await Services.SettingFactory.LoadSettingsAsync<Smartstore.Core.Common.Configuration.MeasureSettings>()).BaseWeightId;
        var unit = await _db.MeasureWeights.AsNoTracking().Where(x => x.Id == baseId).Select(x => x.SystemKeyword).FirstOrDefaultAsync();
        return (unit ?? "kg").ToLowerInvariant() switch
        {
            "lb" => Math.Round(kg * 2.20462m, 2),
            "ounce" or "oz" => Math.Round(kg * 35.274m, 1),
            "gram" or "g" => Math.Round(kg * 1000m, 0),
            _ => kg,
        };
    }

    [HttpPost, Route("chitrio/seed-demo"), WebhookEndpoint, IgnoreAntiforgeryToken]
    public async Task<IActionResult> Seed(string token, string set = "sweets", int taxCategoryId = 0)
    {
        var settings = await Services.SettingFactory.LoadSettingsAsync<ChitrioStoreSettings>();
        if (settings.SeedToken.IsEmpty() || token != settings.SeedToken) return NotFound();

        var dir = Path.Combine(DemoRoot, SetFolder(set));
        var items = JsonSerializer.Deserialize<List<Item>>(await System.IO.File.ReadAllTextAsync(Path.Combine(dir, "products.json")));
        var log = new List<string>();

        // A set with a store.json (the international sets) can reuse another set's photos, name its tax category and carry its shop texts.
        var meta = await MetaAsync(dir);
        var photoDir = meta?.photos.HasValue() == true ? Path.Combine(DemoRoot, SetFolder(meta.photos)) : dir;
        if (taxCategoryId == 0 && meta?.taxCategory != null)
        {
            foreach (var n in meta.taxCategory)
            {
                taxCategoryId = await _db.TaxCategories.AsNoTracking().Where(x => x.Name == n).Select(x => x.Id).FirstOrDefaultAsync();
                if (taxCategoryId > 0) break;
            }
        }
        Smartstore.Core.Catalog.Attributes.ProductAttribute sizeAttr = null;

        // Categories
        var cats = new Dictionary<string, Category>();
        var catOrder = 0;
        foreach (var catName in (meta?.categories ?? Array.Empty<string>()).Concat(items.Select(x => x.cat)).Concat(items.Where(x => x.cat2.HasValue()).Select(x => x.cat2)).Distinct())
        {
            var cat = await _db.Categories.FirstOrDefaultAsync(x => x.Name == catName && !x.Deleted);
            if (cat == null)
            {
                cat = new Category { Name = catName, Published = true, DisplayOrder = ++catOrder, ShowOnHomePage = true, CreatedOnUtc = DateTime.UtcNow, UpdatedOnUtc = DateTime.UtcNow };
                _db.Categories.Add(cat);
                await _db.SaveChangesAsync();
                await _urlService.SaveSlugAsync(cat, catName, true);
                log.Add("category " + catName);
            }
            cats[catName] = cat;
        }

        var order = 0;
        foreach (var it in items)
        {
            order++;
            if (await _db.Products.AnyAsync(x => x.Sku == "DEMO-" + it.slug && !x.Deleted)) continue;

            var p = new Product
            {
                Name = it.name,
                Sku = "DEMO-" + it.slug,
                ShortDescription = it.desc.Split('.')[0] + ".",
                FullDescription = $"<p>{it.desc}</p>{(string.IsNullOrEmpty(it.weight) ? "" : $"<p><b>Net weight:</b> {it.weight}.</p>")}"
                    + (it.sizeNote.HasValue() ? $"<p><b>Size:</b> {it.sizeNote}</p>" : "") + (it.care.HasValue() ? $"<p><b>Fabric and care:</b> {it.care}</p>" : "")
                    + "<p>Demo product for illustration only.</p>",
                ProductType = ProductType.SimpleProduct,
                Visibility = ProductVisibility.Full,
                Published = true,
                Price = it.price,
                ComparePrice = it.old ?? 0,
                TaxCategoryId = taxCategoryId,
                IsShippingEnabled = true,
                Weight = it.wkg.HasValue ? await WeightAsync(it.wkg.Value) : 0.5m,
                IsFreeShipping = false,
                OrderMinimumQuantity = 1,
                OrderMaximumQuantity = 20,
                ManageInventoryMethod = ManageInventoryMethod.DontManageStock,
                ShowOnHomePage = order <= 8,
                HomePageDisplayOrder = order,
                AllowCustomerReviews = true,
                IsTaxExempt = false,
                CreatedOnUtc = DateTime.UtcNow,
                UpdatedOnUtc = DateTime.UtcNow
            };
            _db.Products.Add(p);
            await _db.SaveChangesAsync();
            await _urlService.SaveSlugAsync(p, it.name, true);

            _db.ProductCategories.Add(new ProductCategory { ProductId = p.Id, CategoryId = cats[it.cat].Id, DisplayOrder = order });
            if (it.cat2.HasValue() && cats.ContainsKey(it.cat2))
            {
                _db.ProductCategories.Add(new ProductCategory { ProductId = p.Id, CategoryId = cats[it.cat2].Id, DisplayOrder = order });
            }

            // Sizes as a real option on the product page (buyer must pick one).
            if (it.sizes is { Length: > 0 })
            {
                sizeAttr ??= await _db.ProductAttributes.FirstOrDefaultAsync(x => x.Name == "Size");
                if (sizeAttr == null)
                {
                    sizeAttr = new Smartstore.Core.Catalog.Attributes.ProductAttribute { Name = "Size", AllowFiltering = true, DisplayOrder = 10 };
                    _db.ProductAttributes.Add(sizeAttr);
                    await _db.SaveChangesAsync();
                }
                var pva = new Smartstore.Core.Catalog.Attributes.ProductVariantAttribute
                {
                    ProductId = p.Id, ProductAttributeId = sizeAttr.Id, IsRequired = true,
                    AttributeControlType = Smartstore.Core.Catalog.Attributes.AttributeControlType.Boxes, DisplayOrder = 1,
                };
                _db.ProductVariantAttributes.Add(pva);
                await _db.SaveChangesAsync();
                var n = 0;
                foreach (var size in it.sizes)
                {
                    _db.ProductVariantAttributeValues.Add(new Smartstore.Core.Catalog.Attributes.ProductVariantAttributeValue
                    {
                        ProductVariantAttributeId = pva.Id, Name = size, DisplayOrder = ++n, Quantity = 1,
                    });
                }
            }

            await using (var fs = System.IO.File.OpenRead(Path.Combine(photoDir, it.slug + ".webp")))
            {
                var file = await _media.SaveFileAsync("catalog/" + it.slug + ".webp", fs, false, DuplicateFileHandling.Rename);
                _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = p.Id, MediaFileId = file.Id, DisplayOrder = 1 });
                p.MainPictureId = file.Id;
                if (cats[it.cat].MediaFileId == null) cats[it.cat].MediaFileId = file.Id;
                else if (it.cat2.HasValue() && cats.TryGetValue(it.cat2, out var c2) && c2.MediaFileId == null) c2.MediaFileId = file.Id;
            }
            await _db.SaveChangesAsync();
            log.Add("product " + it.name);
        }

        // Shop texts of the set (hero, announcement bar, demo notice). No Hindi versions for these sets.
        if (meta != null)
        {
            settings.Vertical = meta.vertical ?? settings.Vertical;
            settings.HeroImageUrl = meta.heroImage ?? settings.HeroImageUrl;
            settings.HeroMobileImageUrl = meta.heroMobileImage ?? settings.HeroMobileImageUrl;
            settings.HeroLink = meta.heroLink ?? settings.HeroLink;
            settings.HeroTitle = meta.heroTitle ?? settings.HeroTitle;
            settings.HeroSubtitle = meta.heroSubtitle ?? settings.HeroSubtitle;
            settings.HeroCta = meta.heroCta ?? settings.HeroCta;
            settings.Announcement = meta.announcement ?? settings.Announcement;
            settings.DemoNotice = meta.demoNotice ?? settings.DemoNotice;
            settings.HeroTitleHi = settings.HeroSubtitleHi = settings.HeroCtaHi = settings.AnnouncementHi = settings.DemoNoticeHi = null;
            log.Add("shop texts");
        }

        settings.SeedToken = string.Empty;
        await Services.SettingFactory.SaveSettingsAsync(settings);
        return Json(new { ok = true, log });
    }

    /// <summary>
    /// Re-runnable: swaps each demo product's picture for wwwroot/demo/&lt;set&gt;/&lt;slug&gt;.webp when that file changed (size differs).
    /// Uses the one-time SeedToken (set it via SQL first); the token is cleared afterwards.
    /// </summary>
    [HttpPost, Route("chitrio/refresh-demo-photos"), WebhookEndpoint, IgnoreAntiforgeryToken]
    public async Task<IActionResult> RefreshPhotos(string token, string set = "sweets")
    {
        var settings = await Services.SettingFactory.LoadSettingsAsync<ChitrioStoreSettings>();
        if (settings.SeedToken.IsEmpty() || token != settings.SeedToken) return NotFound();

        var dir = Path.Combine(DemoRoot, SetFolder(set));
        var items = JsonSerializer.Deserialize<List<Item>>(await System.IO.File.ReadAllTextAsync(Path.Combine(dir, "products.json")));
        var log = new List<string>();
        var meta = await MetaAsync(dir);
        var photoDir = meta?.photos.HasValue() == true ? Path.Combine(DemoRoot, SetFolder(meta.photos)) : dir;

        foreach (var it in items)
        {
            var path = Path.Combine(photoDir, it.slug + ".webp");
            if (!System.IO.File.Exists(path)) { log.Add("missing " + it.slug); continue; }
            var p = await _db.Products.FirstOrDefaultAsync(x => x.Sku == "DEMO-" + it.slug && !x.Deleted);
            if (p == null) { log.Add("no product " + it.slug); continue; }

            var len = new FileInfo(path).Length;
            var oldId = p.MainPictureId;
            var old = oldId.HasValue ? await _db.MediaFiles.FindAsync(oldId.Value) : null;
            if (old != null && old.Size == len) { log.Add("same " + it.slug); continue; }

            MediaFileInfo file;
            await using (var fs = System.IO.File.OpenRead(path))
            {
                file = await _media.SaveFileAsync("catalog/" + it.slug + ".webp", fs, false, DuplicateFileHandling.Rename);
            }

            var links = await _db.ProductMediaFiles.Where(x => x.ProductId == p.Id).ToListAsync();
            _db.ProductMediaFiles.RemoveRange(links);
            _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = p.Id, MediaFileId = file.Id, DisplayOrder = 1 });
            p.MainPictureId = file.Id;
            p.UpdatedOnUtc = DateTime.UtcNow;

            if (oldId.HasValue)
            {
                var catsUsingOld = await _db.Categories.Where(x => x.MediaFileId == oldId).ToListAsync();
                catsUsingOld.Each(c => c.MediaFileId = file.Id);
            }
            await _db.SaveChangesAsync();

            if (old != null)
            {
                try { await _media.DeleteFileAsync(old, true, true); } catch { /* keep going */ }
            }
            log.Add("replaced " + it.slug);
        }

        settings.SeedToken = string.Empty;
        await Services.SettingFactory.SaveSettingsAsync(settings);
        return Json(new { ok = true, log });
    }
}
