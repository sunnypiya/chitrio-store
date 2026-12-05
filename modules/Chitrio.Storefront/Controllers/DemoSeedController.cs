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

    record Item(string slug, string name, string cat, decimal price, decimal? old, string weight, string desc);

    [HttpPost, Route("chitrio/seed-demo"), WebhookEndpoint, IgnoreAntiforgeryToken]
    public async Task<IActionResult> Seed(string token, string set = "sweets", int taxCategoryId = 0)
    {
        var settings = await Services.SettingFactory.LoadSettingsAsync<ChitrioStoreSettings>();
        if (settings.SeedToken.IsEmpty() || token != settings.SeedToken) return NotFound();

        var dir = Path.Combine(AppContext.BaseDirectory, "Modules", "Chitrio.Storefront", "wwwroot", "demo", set == "fashion" ? "fashion" : "sweets");
        var items = JsonSerializer.Deserialize<List<Item>>(await System.IO.File.ReadAllTextAsync(Path.Combine(dir, "products.json")));
        var log = new List<string>();

        // Categories
        var cats = new Dictionary<string, Category>();
        var catOrder = 0;
        foreach (var catName in items.Select(x => x.cat).Distinct())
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
                FullDescription = $"<p>{it.desc}</p>{(string.IsNullOrEmpty(it.weight) ? "" : $"<p><b>Net weight:</b> {it.weight}.</p>")}<p>Demo product for illustration only.</p>",
                ProductType = ProductType.SimpleProduct,
                Visibility = ProductVisibility.Full,
                Published = true,
                Price = it.price,
                ComparePrice = it.old ?? 0,
                TaxCategoryId = taxCategoryId,
                IsShippingEnabled = true,
                Weight = 0.5m,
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

            await using (var fs = System.IO.File.OpenRead(Path.Combine(dir, it.slug + ".webp")))
            {
                var file = await _media.SaveFileAsync("catalog/" + it.slug + ".webp", fs, false, DuplicateFileHandling.Rename);
                _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = p.Id, MediaFileId = file.Id, DisplayOrder = 1 });
                p.MainPictureId = file.Id;
                if (cats[it.cat].MediaFileId == null) cats[it.cat].MediaFileId = file.Id;
            }
            await _db.SaveChangesAsync();
            log.Add("product " + it.name);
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

        var dir = Path.Combine(AppContext.BaseDirectory, "Modules", "Chitrio.Storefront", "wwwroot", "demo", set == "fashion" ? "fashion" : "sweets");
        var items = JsonSerializer.Deserialize<List<Item>>(await System.IO.File.ReadAllTextAsync(Path.Combine(dir, "products.json")));
        var log = new List<string>();

        foreach (var it in items)
        {
            var path = Path.Combine(dir, it.slug + ".webp");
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
