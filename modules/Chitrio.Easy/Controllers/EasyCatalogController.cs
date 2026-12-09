using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Chitrio.Easy.Models;
using Chitrio.Easy.Services;
using Chitrio.Easy.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Attributes;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Checkout.Orders;
using Smartstore.Core.Checkout.Shipping;
using Smartstore.Core.Configuration;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Data;
using Smartstore.Core.Identity;
using Smartstore.Core.Security;
using Smartstore.Core.Seo;
using Smartstore.Web.Controllers;

namespace Chitrio.Easy.Controllers;

/// <summary>
/// Catalog power pack of the owner app: sizes/colours/weights with stock per variant, many photos at once,
/// spreadsheet / pasted list import without duplicates, bulk edit with undo, barcode scan and stock count,
/// copy, recycle bin. Same gate as <see cref="EasyController"/> (chitrioeasy permission).
/// </summary>
[AutoValidateAntiforgeryToken]
public class EasyCatalogController : ModuleController
{
    private const long MaxPhotoBytes = 12L * 1024 * 1024;

    private readonly SmartDbContext _db;
    private readonly IMediaService _media;
    private readonly ISettingService _settingService;
    private readonly CatalogService _catalog;
    private readonly CatalogImport _import;
    private readonly EasySettings _settings;
    private readonly IUrlService _urlService;

    public EasyCatalogController(SmartDbContext db, IMediaService media, ISettingService settingService, CatalogService catalog, CatalogImport import, EasySettings settings,
        Smartstore.Core.Seo.IUrlService urlService)
    {
        _urlService = urlService;
        _db = db;
        _media = media;
        _settingService = settingService;
        _catalog = catalog;
        _import = import;
        _settings = settings;
    }

    private int Thr => Math.Max(1, _settings.LowStockThreshold);

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        var customer = Services.WorkContext.CurrentCustomer;
        bool json = Request.Headers.Accept.ToString().Contains("application/json") || Request.Path.Value?.EndsWith(".json") == true;
        if (!customer.IsRegistered())
        {
            context.Result = json ? StatusCode(401) : Redirect("/login?returnUrl=" + Uri.EscapeDataString(Request.Path + Request.QueryString));
            return;
        }
        if (!await Services.Permissions.AuthorizeAsync(EasyPermissions.Self))
        {
            context.Result = json ? StatusCode(403) : Redirect("/easy");
            return;
        }
        // Each action also needs its core permission (products read/create/update/delete) - see EasyAccess.
        var action = context.ActionDescriptor.RouteValues.TryGetValue("action", out var a) ? a : "";
        var need = EasyAccess.Required(true, action, context.ActionArguments, HttpMethods.IsPost(Request.Method));
        if (need.Length > 0 && !await EasyAccess.AllowedAsync(Services.Permissions, need))
        {
            if (json) { context.Result = StatusCode(403); return; }
            Flash("no_perm", "err");
            context.Result = LocalRedirect(EasyAccess.BackUrl(Request));
            return;
        }
        await next();
    }

    private string Lang()
    {
        if (!EasyCountry.Gate(HttpContext).Hindi) return EasyText.English;
        var c = Request.Cookies[EasyController.LangCookie];
        return c is EasyText.English or EasyText.Hindi ? c : EasyText.Hindi;
    }

    private async Task<T> PageAsync<T>(string titleKey, string back = "/easy/products") where T : EasyPage, new()
    {
        var store = Services.StoreContext.CurrentStore;
        var info = await Services.SettingFactory.LoadSettingsAsync<Smartstore.Core.Common.Configuration.StoreInformationSettings>(store.Id);
        var m = new T
        {
            Lang = Lang(),
            ShopName = EasyController.CleanShopName(store.Name),
            ShopUrl = store.GetBaseUrl(),
            Tab = "products",
            StoreClosed = info.StoreClosed,
            CanFullAdmin = await Services.Permissions.AuthorizeAsync(Permissions.System.AccessBackend),
            Can = await EasyAccess.LoadAsync(HttpContext, Services.Permissions),
        };
        EasyCountry.Apply(m, HttpContext, Services);
        m.Title = m.T(titleKey);
        m.Waiting = await _db.Orders.CountAsync(o => !o.Deleted && (o.OrderStatusId == (int)OrderStatus.Pending
            || (o.OrderStatusId == (int)OrderStatus.Processing && (o.ShippingStatusId == (int)ShippingStatus.NotYetShipped || o.ShippingStatusId == (int)ShippingStatus.PartiallyShipped))));
        if (TempData["easy_flash"] is string f)
        {
            m.Flash = TempData["easy_flash_args"] is string fa ? m.T(f, fa.Split('')) : m.T(f);
            m.FlashTone = TempData["easy_tone"] as string ?? "ok";
        }
        ViewData["Back"] = back;
        return m;
    }

    private void Flash(string key, string tone = "ok", params object[] args)
    {
        TempData["easy_flash"] = key;
        if (args.Length > 0) TempData["easy_flash_args"] = string.Join("", args.Select(a => a?.ToString() ?? ""));
        TempData["easy_tone"] = tone;
    }

    private async Task<Dictionary<int, string>> ThumbsAsync(IEnumerable<int> fileIds, int size)
    {
        var ids = fileIds.Where(x => x > 0).Distinct().ToArray();
        var result = new Dictionary<int, string>();
        if (ids.Length == 0) return result;
        foreach (var f in await _media.GetFilesByIdsAsync(ids)) result[f.Id] = _media.GetUrl(f, size, null, false);
        return result;
    }

    private async Task<List<(int Id, string Name)>> CategoriesAsync()
        => (await _db.Categories.AsNoTracking().Where(c => !c.Deleted).OrderBy(c => c.DisplayOrder).ThenBy(c => c.Name)
            .Select(c => new { c.Id, c.Name }).ToListAsync()).Select(c => (c.Id, c.Name)).ToList();

    private async Task<bool> AiReadyAsync()
    {
        try { return (await _settingService.GetSettingByKeyAsync<string>("ChitrioAiSettings.ApiKey")).HasValue(); }
        catch { return false; }
    }

    // ------------------------------------------------------------------------------------------ tools hub --

    [HttpGet, Route("easy/catalog")]
    public async Task<IActionResult> Tools()
    {
        var m = await PageAsync<CatalogToolsModel>("cat_tools");
        m.LowStockThreshold = Thr;
        m.AutoHide = _settings.AutoHideOutOfStock;
        m.Drafts = await DraftIdsQuery().CountAsync();
        m.Deleted = await _db.Products.IgnoreQueryFilters().CountAsync(p => p.Deleted && p.Visibility != ProductVisibility.Hidden);
        return View("Tools", m);
    }

    [HttpPost, Route("easy/catalog/settings")]
    public async Task<IActionResult> ToolsSave(int lowStock, bool autoHide)
    {
        await _settingService.ApplySettingAsync("EasySettings.LowStockThreshold", Math.Clamp(lowStock, 1, 1000));
        await _settingService.ApplySettingAsync("EasySettings.AutoHideOutOfStock", autoHide);
        await _db.SaveChangesAsync();
        // Apply the hide rule to products that count pieces.
        var counted = await _db.Products.Where(p => !p.Deleted && p.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStock).ToListAsync();
        foreach (var p in counted)
        {
            if (autoHide) CatalogService.AutoHide(p);
            else if (p.LowStockActivity == LowStockActivity.Unpublish)
            {
                p.LowStockActivity = LowStockActivity.Nothing;
                if (!p.Published && p.StockQuantity <= 0) p.Published = true; // it was only hidden because it sold out
            }
        }
        await _db.SaveChangesAsync();
        Flash("saved");
        return LocalRedirect("/easy/catalog");
    }

    // ------------------------------------------------------------------------------------------ variants --

    [HttpGet, Route("easy/products/{id:int}/variants")]
    public async Task<IActionResult> Variants(int id)
    {
        var p = await _db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (p == null) return LocalRedirect("/easy/products");
        var m = await PageAsync<VariantsModel>("var_title", $"/easy/products/{id}");
        m.ProductId = p.Id;
        m.ProductName = p.Name;
        m.BasePrice = p.Price;
        m.BaseSku = p.Sku;
        var opts = await _catalog.OptionsAsync(p.Id);
        m.Options = opts.Select(o => new VariantsModel.Opt
        {
            Name = o.ProductAttribute.Name,
            Values = o.ProductVariantAttributeValues.OrderBy(v => v.DisplayOrder).Select(v => (v.Name, v.Color)).ToList()
        }).ToList();
        m.Rows = await _catalog.VariantsAsync(p.Id);
        var photoIds = await _db.ProductMediaFiles.AsNoTracking().Where(x => x.ProductId == p.Id).OrderBy(x => x.DisplayOrder).Select(x => x.MediaFileId).ToListAsync();
        var thumbs = await ThumbsAsync(photoIds, 128);
        m.Photos = photoIds.Where(thumbs.ContainsKey).Select(x => (x, thumbs[x])).ToList();
        m.Kind = m.Options.Any(o => o.Name.Equals(CatalogCore.OptWeight, StringComparison.OrdinalIgnoreCase)) ? "weight"
            : m.Options.Count > 0 ? "size" : await GuessKindAsync(p.Id);
        return View("Variants", m);
    }

    /// <summary>Sweets/grocery shops sell by weight, clothes by size: pre-pick the right chips.</summary>
    private async Task<string> GuessKindAsync(int productId)
    {
        var vertical = (await _settingService.GetSettingByKeyAsync<string>("ChitrioStoreSettings.Vertical", "")).EmptyNull()?.ToLowerInvariant() ?? "";
        if (vertical.Contains("sweet") || vertical.Contains("grocery") || vertical.Contains("food") || vertical.Contains("kirana")) return "weight";
        if (vertical.Contains("fashion") || vertical.Contains("cloth") || vertical.Contains("apparel")) return "size";
        var cat = await _db.ProductCategories.Where(x => x.ProductId == productId).Select(x => x.Category.Name).FirstOrDefaultAsync() ?? "";
        return System.Text.RegularExpressions.Regex.IsMatch(cat, "(?i)sweet|mithai|namkeen|dry ?fruit|grocery|masala|tea|ghee|मिठाई") ? "weight" : "size";
    }

    [HttpPost, Route("easy/products/{id:int}/options")]
    public async Task<IActionResult> SaveOptions(int id, IFormCollection form)
    {
        var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (p == null) return LocalRedirect("/easy/products");
        var defs = new List<CatalogService.OptionDef>();
        for (int i = 0; i < 3; i++)
        {
            var name = ((string)form[$"opt{i}_name"])?.Trim();
            var vals = ((string)form[$"opt{i}_values"] ?? "").Split(new[] { ',', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(v => v.Truncate(60)).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToList();
            if (name.IsEmpty() || vals.Count == 0) continue;
            name = NormOptionName(name);
            if (name == CatalogCore.OptWeight) vals = vals.Select(CatalogCore.NormWeight).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (name == CatalogCore.OptSize) vals = vals.Select(CatalogCore.CanonSize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (name == CatalogCore.OptColour) vals = vals.Select(CatalogCore.CanonColour).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (defs.Any(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            defs.Add(new CatalogService.OptionDef { Name = name, Values = vals.Select(v => (v, (string)null)).ToList() });
        }
        var total = defs.Aggregate(1, (a, d) => a * d.Values.Count);
        if (total > 200)
        {
            Flash("var_too_many", "err");
            return LocalRedirect($"/easy/products/{id}/variants");
        }
        // Stock the plain product had goes to the first new variant instead of being lost.
        int carry = p.ManageInventoryMethod == ManageInventoryMethod.ManageStock ? Math.Max(0, p.StockQuantity) : -1;
        bool wasPlain = p.ManageInventoryMethod != ManageInventoryMethod.ManageStockByAttributes;
        var (added, removed) = await _catalog.SetOptionsAsync(p, defs, p.Sku);
        if (wasPlain && defs.Count > 0)
        {
            var first = await _db.ProductVariantAttributeCombinations.Where(c => c.ProductId == p.Id).OrderBy(c => c.Id).ToListAsync();
            foreach (var c in first) c.AllowOutOfStockOrders = carry < 0; // "always available" product stays always available
            if (carry > 0 && first.Count > 0) first[0].StockQuantity = carry;
            await _db.SaveChangesAsync();
            await _catalog.RefreshVariantProductAsync(p);
        }
        if (defs.Count == 0)
        {
            // All options removed: back to a plain product, stock = what the variants had.
            int sum = p.StockQuantity;
            p.ManageInventoryMethod = ManageInventoryMethod.ManageStock;
            p.StockQuantity = Math.Max(0, sum);
            await _db.SaveChangesAsync();
        }
        Flash("var_saved_opts", "ok", added, removed);
        return LocalRedirect($"/easy/products/{id}/variants#grid");
    }

    private static string NormOptionName(string s)
    {
        var t = s.Trim();
        return t.ToLowerInvariant() switch
        {
            "size" or "साइज़" or "साइज" or "नाप" => CatalogCore.OptSize,
            "colour" or "color" or "रंग" => CatalogCore.OptColour,
            "weight" or "वज़न" or "वजन" or "pack" => CatalogCore.OptWeight,
            _ => t.Length > 1 ? char.ToUpperInvariant(t[0]) + t[1..] : t.ToUpperInvariant()
        };
    }

    [HttpPost, Route("easy/products/{id:int}/variants"), RequestSizeLimit(40_000_000)]
    public async Task<IActionResult> SaveVariants(int id, IFormCollection form)
    {
        var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (p == null) return LocalRedirect("/easy/products");
        var combos = await _db.ProductVariantAttributeCombinations.Where(c => c.ProductId == id).ToListAsync();
        var errors = new List<string>();
        var skus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in combos)
        {
            string F(string k) => ((string)form[$"{k}_{c.Id}"])?.Trim();
            if (!form.ContainsKey($"stock_{c.Id}")) continue;
            var st = F("stock");
            if (st.IsEmpty()) { c.AllowOutOfStockOrders = true; c.StockQuantity = 0; }
            else if (CatalogCore.TryInt(st, out var n)) { c.AllowOutOfStockOrders = false; c.StockQuantity = n; }
            var pr = F("price");
            if (pr.IsEmpty()) c.Price = null;
            else if (CatalogCore.TryMoney(pr, out var money) && money > 0) c.Price = money == p.Price ? null : Math.Round(money, 2);
            var sku = CatalogCore.NormCode(F("sku"));
            if (sku.Length > 0)
            {
                if (!skus.Add(sku) || await _db.Products.AnyAsync(x => x.Sku == sku && !x.Deleted && x.Id != p.Id)
                    || await _db.ProductVariantAttributeCombinations.AnyAsync(x => x.Sku == sku && x.Id != c.Id && !x.Product.Deleted && x.ProductId != p.Id))
                {
                    errors.Add(sku);
                }
                else c.Sku = sku.Truncate(400);
            }
            var code = CatalogCore.NormCode(F("barcode"));
            c.Gtin = code.Length > 0 ? code.Truncate(400) : null;
            c.IsActive = form[$"active_{c.Id}"].Contains("true");
            var photo = form.Files.GetFile($"photo_{c.Id}");
            if (photo != null && photo.Length > 0 && photo.Length <= MaxPhotoBytes && (photo.ContentType ?? "").StartsWith("image/"))
            {
                await using var s = photo.OpenReadStream();
                var fid = await _catalog.AddPhotoAsync(p, s, photo.ContentType, false);
                c.SetAssignedMediaIds(new[] { fid });
            }
            else if (int.TryParse(F("pic"), out var pic))
            {
                c.SetAssignedMediaIds(pic > 0 ? new[] { pic } : null);
            }
        }
        await _db.SaveChangesAsync();
        await _catalog.RefreshVariantProductAsync(p);
        if (errors.Count > 0) Flash("var_sku_taken", "err", string.Join(", ", errors));
        else Flash("saved");
        return LocalRedirect($"/easy/products/{id}/variants#grid");
    }

    // ------------------------------------------------------------------------------------------ copy / delete / restore --

    [HttpPost, Route("easy/products/{id:int}/copy")]
    public async Task<IActionResult> Copy(int id, [FromServices] IProductCloner cloner)
    {
        var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (p == null) return LocalRedirect("/easy/products");
        var name = (Lang() == EasyText.English ? "Copy of " : "कॉपी: ") + p.Name;
        var copy = await cloner.CloneProductAsync(p, name.Truncate(400), false, false);
        // A copy must not share codes with the original (scanner and import would mix them up).
        copy.Sku = null;
        copy.Gtin = null;
        foreach (var c in await _db.ProductVariantAttributeCombinations.Where(c => c.ProductId == copy.Id).ToListAsync()) { c.Sku = null; c.Gtin = null; }
        await _db.SaveChangesAsync();
        Flash("copied_product");
        return LocalRedirect($"/easy/products/{copy.Id}");
    }

    [HttpPost, Route("easy/products/{id:int}/delete")]
    public async Task<IActionResult> Delete(int id)
    {
        var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id && !x.Deleted);
        if (p != null)
        {
            _db.Products.Remove(p); // soft delete: it goes to the recycle bin
            await _db.SaveChangesAsync();
            Flash("deleted_product", "ok", p.Name);
        }
        return LocalRedirect("/easy/products");
    }

    [HttpGet, Route("easy/trash")]
    public async Task<IActionResult> Trash()
    {
        var m = await PageAsync<TrashModel>("trash_title", "/easy/catalog");
        var rows = await _db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => p.Deleted && p.Visibility != ProductVisibility.Hidden)
            .OrderByDescending(p => p.UpdatedOnUtc).Take(100).Select(p => new { p.Id, p.Name, p.Price, p.MainPictureId, p.UpdatedOnUtc }).ToListAsync();
        var thumbs = await ThumbsAsync(rows.Where(r => r.MainPictureId.HasValue).Select(r => r.MainPictureId.Value), 128);
        m.Rows = rows.Select(r => new ProductRow { Id = r.Id, Name = r.Name, Price = r.Price, Thumb = r.MainPictureId is int pid && thumbs.TryGetValue(pid, out var u) ? u : null }).ToList();
        return View("Trash", m);
    }

    [HttpPost, Route("easy/trash/{id:int}/restore")]
    public async Task<IActionResult> Restore(int id, [FromServices] IProductService products)
    {
        var n = await products.RestoreProductsAsync(new[] { id }, false);
        Flash(n > 0 ? "restored_product" : "step_failed", n > 0 ? "ok" : "err");
        return LocalRedirect(n > 0 ? $"/easy/products/{id}" : "/easy/trash");
    }

    // ------------------------------------------------------------------------------------------ import --

    [HttpGet, Route("easy/import")]
    public async Task<IActionResult> Import()
    {
        var m = await PageAsync<ImportModel>("imp_title", "/easy/catalog");
        return View("Import", m);
    }

    [HttpGet, Route("easy/import/template.{ext}"), IgnoreAntiforgeryToken]
    public IActionResult Template(string ext)
    {
        if (ext == "csv") return File(System.Text.Encoding.UTF8.GetBytes(CatalogCore.TemplateCsv()), "text/csv; charset=utf-8", "products-template.csv");
        return File(CatalogCore.TemplateXlsx(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "products-template.xlsx");
    }

    [HttpPost, Route("easy/import/preview"), RequestSizeLimit(12_000_000)]
    public async Task<IActionResult> ImportPreview(IFormFile file, string text)
    {
        List<SheetRow> rows;
        List<string> unknown;
        string error = null, source;
        if (file != null && file.Length > 0)
        {
            if (file.Length > 10_000_000) { Flash("imp_err_big", "err"); return LocalRedirect("/easy/import"); }
            await using var s = file.OpenReadStream();
            using var ms = new MemoryStream();
            await s.CopyToAsync(ms);
            ms.Position = 0;
            rows = CatalogImport.Read(ms, file.FileName, out error, out unknown);
            source = Path.GetFileName(file.FileName);
        }
        else
        {
            rows = CatalogImport.ReadText(text, out unknown);
            source = "text";
            if (rows.Count == 0) error = "imp_err_empty";
        }
        if (error != null) { Flash(error, "err"); return LocalRedirect("/easy/import"); }

        var m = await PageAsync<ImportModel>("imp_preview_title", "/easy/import");
        m.Token = CatalogImport.Stash(Services.WorkContext.CurrentCustomer.Id, rows, source);
        m.Preview = await _import.PreviewAsync(rows);
        m.Unknown = unknown;
        m.Source = source;
        return View("ImportPreview", m);
    }

    [HttpPost, Route("easy/import/apply")]
    public async Task<IActionResult> ImportApply(string token, string stockMode)
    {
        var cid = Services.WorkContext.CurrentCustomer.Id;
        var st = CatalogImport.Load(cid, token);
        if (st == null) { Flash("imp_err_expired", "err"); return LocalRedirect("/easy/import"); }
        var r = await _import.ApplyAsync(st.Rows, stockMode, _settings.AutoHideOutOfStock);
        CatalogImport.Drop(cid, token);
        Flash("imp_done", "ok", r.Created, r.Updated, r.Skipped);
        return LocalRedirect("/easy/products");
    }

    // ------------------------------------------------------------------------------------------ many photos --

    private IQueryable<int> DraftIdsQuery()
        => _db.GenericAttributes.Where(a => a.KeyGroup == nameof(Product) && a.Key == CatalogService.DraftKey && a.Value == "1")
            .Select(a => a.EntityId).Where(eid => _db.Products.Any(p => p.Id == eid && !p.Deleted));

    [HttpGet, Route("easy/photos")]
    public async Task<IActionResult> Photos()
    {
        var m = await PageAsync<PhotosModel>("ph_title", "/easy/products");
        var ids = await DraftIdsQuery().ToListAsync();
        var ps = await _db.Products.AsNoTracking().Include(p => p.ProductCategories).Where(p => ids.Contains(p.Id)).OrderBy(p => p.Id).ToListAsync();
        var pics = await _db.ProductMediaFiles.AsNoTracking().Where(x => ids.Contains(x.ProductId)).Select(x => new { x.ProductId, x.MediaFileId, x.DisplayOrder }).ToListAsync();
        var thumbs = await ThumbsAsync(pics.Select(x => x.MediaFileId), 256);
        var big = await ThumbsAsync(ps.Where(p => p.MainPictureId.HasValue).Select(p => p.MainPictureId.Value), 1024);
        foreach (var p in ps)
        {
            var match = await _catalog.FindByNameAsync(CatalogCore.NormName(p.Name), p.Id);
            if (match != null && ids.Contains(match.Id)) match = null;
            var info = match != null ? (await _catalog.StockAsync(new[] { match.Id }, Thr)).GetValueOrDefault(match.Id) : null;
            m.Drafts.Add(new PhotosModel.Draft
            {
                Id = p.Id,
                Name = p.Name.StartsWith("~") ? "" : p.Name,
                Price = p.Price > 0 ? p.Price : null,
                Stock = p.ManageInventoryMethod == ManageInventoryMethod.ManageStock ? p.StockQuantity : null,
                CategoryId = p.ProductCategories.OrderBy(c => c.DisplayOrder).Select(c => c.CategoryId).FirstOrDefault(),
                Desc = p.ShortDescription,
                Thumbs = pics.Where(x => x.ProductId == p.Id).OrderBy(x => x.DisplayOrder).Select(x => thumbs.GetValueOrDefault(x.MediaFileId)).Where(x => x != null).ToList(),
                BigPhoto = p.MainPictureId is int mp ? big.GetValueOrDefault(mp) : null,
                MatchId = match?.Id,
                MatchName = match?.Name,
                MatchStock = info?.Tracked == true ? info.Total : null,
            });
        }
        m.Categories = await CategoriesAsync();
        m.AiReady = await AiReadyAsync();
        return View("Photos", m);
    }

    /// <summary>One photo per call (the phone uploads them one by one, already shrunk). draftId = add to that draft's gallery.</summary>
    [HttpPost, Route("easy/photos/add"), RequestSizeLimit(14_000_000)]
    public async Task<IActionResult> PhotoAdd(IFormFile photo, int draftId = 0, string name = null)
    {
        if (photo == null || photo.Length == 0 || photo.Length > MaxPhotoBytes || !(photo.ContentType ?? "").StartsWith("image/"))
            return Json(new { ok = false, error = EasyText.T(Lang(), "err_photo") });
        Product p = null;
        if (draftId > 0)
        {
            p = await _db.Products.FirstOrDefaultAsync(x => x.Id == draftId && !x.Deleted);
        }
        if (p == null)
        {
            // Name from the file name when it is a real name ("kaju-katli.jpg"), else a placeholder the owner replaces.
            var guess = CleanFileName(name ?? photo.FileName);
            p = await _catalog.NewProductAsync(guess ?? "~" + DateTime.UtcNow.ToString("HHmmss"), 0, false);
            _db.GenericAttributes.Add(new Smartstore.Core.Common.GenericAttribute { KeyGroup = nameof(Product), Key = CatalogService.DraftKey, EntityId = p.Id, Value = "1", StoreId = 0 });
            await _db.SaveChangesAsync();
        }
        await using var s = photo.OpenReadStream();
        await _catalog.AddPhotoAsync(p, s, photo.ContentType, false);
        return Json(new { ok = true, id = p.Id });
    }

    private static string CleanFileName(string fileName)
    {
        var n = Path.GetFileNameWithoutExtension(fileName ?? "");
        if (n.IsEmpty()) return null;
        // Camera names (IMG_2024..., DSC0001, PXL_..., WhatsApp Image ...) are not product names.
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"(?i)^(img|dsc|dscn|pxl|photo|image|whatsapp|screenshot|wp|mvimg|cam|20\d\d|\d+)[\W_\d]")) return null;
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\W_\d]+$")) return null;
        n = System.Text.RegularExpressions.Regex.Replace(n, @"[_\-.]+", " ").Trim();
        return n.Length < 2 ? null : (char.ToUpperInvariant(n[0]) + n[1..]).Truncate(120);
    }

    [HttpPost, Route("easy/photos/publish")]
    public async Task<IActionResult> PhotosPublish(IFormCollection form)
    {
        var ids = await DraftIdsQuery().ToListAsync();
        int published = 0, merged = 0, waiting = 0;
        var mergedNames = new List<string>();
        int shared = int.TryParse(form["cat_all"], out var ca) ? ca : 0;
        foreach (var id in ids)
        {
            string F(string k) => ((string)form[$"{k}_{id}"])?.Trim();
            if (!form.ContainsKey($"name_{id}")) continue;
            var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id);
            if (p == null) continue;
            var name = F("name");
            bool hasPrice = CatalogCore.TryMoney(F("price"), out var price) && price > 0;
            bool hasStock = CatalogCore.TryInt(F("stock"), out var stock);
            if (name.HasValue()) p.Name = name.Truncate(400);
            if (hasPrice) p.Price = price;
            var desc = F("desc");
            if (desc != null) p.ShortDescription = desc.NullEmpty()?.Truncate(2000);
            int cat = int.TryParse(F("cat"), out var c1) && c1 > 0 ? c1 : shared;
            if (cat > 0) await _catalog.SetMainCategoryAsync(p.Id, cat);
            if (hasStock) await _catalog.ChangeStockAsync(p, null, "set", stock, false);
            await _db.SaveChangesAsync();
            await _catalog.SetHindiAsync(p, F("namehi"), F("deschi"));
            var tags = F("tags");
            if (tags.HasValue()) await _catalog.SetTagsAsync(p, tags.Split(','));

            // Already in the shop: add the stock (and photos) to it instead of making a second product.
            if (int.TryParse(F("merge"), out var into) && into > 0 && into != p.Id)
            {
                var target = await _db.Products.FirstOrDefaultAsync(x => x.Id == into && !x.Deleted);
                if (target != null)
                {
                    if (hasStock && target.ManageInventoryMethod != ManageInventoryMethod.ManageStockByAttributes)
                        await _catalog.ChangeStockAsync(target, null, "add", stock, _settings.AutoHideOutOfStock);
                    var links = await _db.ProductMediaFiles.Where(x => x.ProductId == p.Id).ToListAsync();
                    int order = await _db.ProductMediaFiles.CountAsync(x => x.ProductId == target.Id);
                    foreach (var l in links) _db.ProductMediaFiles.Add(new ProductMediaFile { ProductId = target.Id, MediaFileId = l.MediaFileId, DisplayOrder = ++order });
                    target.MainPictureId ??= links.FirstOrDefault()?.MediaFileId;
                    _db.ProductMediaFiles.RemoveRange(links);
                    p.MainPictureId = null;
                    await _db.SaveChangesAsync();
                    await ClearDraftAsync(p.Id);
                    p.Visibility = ProductVisibility.Hidden; // merged draft: not shown in the recycle bin
                    _db.Products.Remove(p);
                    await _db.SaveChangesAsync();
                    merged++;
                    mergedNames.Add(target.Name);
                    continue;
                }
            }

            if (p.Name.IsEmpty() || p.Name.StartsWith("~") || !hasPrice) { waiting++; continue; }
            p.Published = true;
            if (!hasStock) p.ManageInventoryMethod = ManageInventoryMethod.DontManageStock;
            else if (_settings.AutoHideOutOfStock) CatalogService.AutoHide(p);
            p.UpdatedOnUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            await _urlService.SaveSlugAsync(p, p.Name, true);
            await ClearDraftAsync(p.Id);
            published++;
        }
        Flash(waiting > 0 ? "ph_done_some" : "ph_done", waiting > 0 ? "info" : "ok", published, merged, waiting);
        return LocalRedirect(waiting > 0 ? "/easy/photos" : "/easy/products");
    }

    private async Task ClearDraftAsync(int productId)
    {
        var a = await _db.GenericAttributes.Where(x => x.KeyGroup == nameof(Product) && x.Key == CatalogService.DraftKey && x.EntityId == productId).ToListAsync();
        _db.GenericAttributes.RemoveRange(a);
        await _db.SaveChangesAsync();
    }

    [HttpPost, Route("easy/photos/{id:int}/discard")]
    public async Task<IActionResult> PhotoDiscard(int id)
    {
        if (await DraftIdsQuery().AnyAsync(x => x == id))
        {
            var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == id);
            await ClearDraftAsync(id);
            if (p != null) { _db.Products.Remove(p); await _db.SaveChangesAsync(); }
        }
        return LocalRedirect("/easy/photos");
    }

    // ------------------------------------------------------------------------------------------ lookups (JSON) --

    [HttpGet, Route("easy/catalog/match.json")]
    public async Task<IActionResult> Match(string name, string sku = null, string barcode = null, int except = 0)
    {
        var m = await _catalog.FindAsync(sku, barcode, name, except);
        if (m == null || m.Product.Id == except) return Json(new { found = false });
        var info = (await _catalog.StockAsync(new[] { m.Product.Id }, Thr)).GetValueOrDefault(m.Product.Id);
        return Json(new { found = true, id = m.Product.Id, name = m.Product.Name, by = m.By, stock = info?.Tracked == true ? info.Total : (int?)null, variants = info?.Variants ?? 0 });
    }

    [HttpGet, Route("easy/catalog/find.json")]
    public async Task<IActionResult> Find(string code)
    {
        var m = await _catalog.FindAsync(code, code, null);
        if (m == null) return Json(new { found = false, code = CatalogCore.NormCode(code) });
        return Json(await ScanResultAsync(m.Product, m.Combo));
    }

    private async Task<object> ScanResultAsync(Product p, ProductVariantAttributeCombination c)
    {
        string label = null;
        if (c != null) label = (await _catalog.VariantsAsync(p.Id)).FirstOrDefault(v => v.Id == c.Id)?.Label;
        var thumb = p.MainPictureId.HasValue ? await _media.GetUrlAsync(p.MainPictureId, 128, null, false) : null;
        bool tracked = c != null ? !c.AllowOutOfStockOrders : p.ManageInventoryMethod == ManageInventoryMethod.ManageStock;
        return new
        {
            found = true, id = p.Id, comboId = c?.Id ?? 0, name = p.Name, variant = label, thumb,
            stock = c != null ? c.StockQuantity : p.ManageInventoryMethod == ManageInventoryMethod.ManageStock ? p.StockQuantity : (int?)null,
            tracked, hasVariants = p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes,
            price = c?.Price ?? p.Price,
        };
    }

    [HttpGet, Route("easy/catalog/search.json")]
    public async Task<IActionResult> Search(string q)
    {
        q = q?.Trim();
        if (q.IsEmpty() || q.Length < 2) return Json(Array.Empty<object>());
        var rows = await _db.Products.AsNoTracking().Where(p => !p.Deleted && p.Visibility != ProductVisibility.Hidden && (p.Name.Contains(q) || p.Sku.Contains(q)))
            .OrderBy(p => p.Name).Take(8).Select(p => new { p.Id, p.Name, p.ManageInventoryMethodId }).ToListAsync();
        var list = new List<object>();
        foreach (var r in rows)
        {
            if (r.ManageInventoryMethodId == (int)ManageInventoryMethod.ManageStockByAttributes)
                foreach (var v in await _catalog.VariantsAsync(r.Id)) list.Add(new { id = r.Id, comboId = v.Id, name = r.Name, variant = v.Label });
            else list.Add(new { id = r.Id, comboId = 0, name = r.Name, variant = (string)null });
        }
        return Json(list.Take(20));
    }

    /// <summary>Stock counter: +1 / -1 (or set) on a product or variant, by code or id.</summary>
    [HttpPost, Route("easy/catalog/count")]
    public async Task<IActionResult> Count(string code, int productId = 0, int comboId = 0, int delta = 1, int? set = null)
    {
        Product p; ProductVariantAttributeCombination c = null;
        if (comboId > 0)
        {
            c = await _db.ProductVariantAttributeCombinations.Include(x => x.Product).FirstOrDefaultAsync(x => x.Id == comboId);
            p = c?.Product;
        }
        else if (productId > 0) p = await _db.Products.FirstOrDefaultAsync(x => x.Id == productId && !x.Deleted);
        else
        {
            var m = await _catalog.FindAsync(code, code, null);
            p = m?.Product; c = m?.Combo;
        }
        if (p == null || p.Deleted) return Json(new { found = false });
        if (c == null && p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes)
            return Json(new { found = true, needVariant = true, id = p.Id, name = p.Name, variants = (await _catalog.VariantsAsync(p.Id)).Select(v => new { comboId = v.Id, v.Label, v.Stock }) });
        if (set.HasValue || delta != 0)
        {
            await _catalog.ChangeStockAsync(p, c, set.HasValue ? "set" : "add", set ?? Math.Clamp(delta, -1000, 1000), _settings.AutoHideOutOfStock);
            if (c != null && c.AllowOutOfStockOrders)
            {
                // counting starts now for this variant
                c.AllowOutOfStockOrders = false;
                await _db.SaveChangesAsync();
                await _catalog.RefreshVariantProductAsync(p);
            }
        }
        var res = await ScanResultAsync(p, c);
        return Json(res);
    }

    /// <summary>Puts a scanned code on a product or variant (only when no other product has it).</summary>
    [HttpPost, Route("easy/catalog/setcode")]
    public async Task<IActionResult> SetCode(string code, int productId, int comboId = 0)
    {
        var norm = CatalogCore.NormCode(code);
        if (norm.Length < 3) return Json(new { ok = false });
        var other = await _catalog.FindAsync(null, norm, null);
        if (other != null && !(other.Product.Id == productId && (other.Combo?.Id ?? 0) == comboId))
            return Json(new { ok = false, taken = other.Product.Name });
        if (comboId > 0)
        {
            var c = await _db.ProductVariantAttributeCombinations.FirstOrDefaultAsync(x => x.Id == comboId && x.ProductId == productId);
            if (c == null) return Json(new { ok = false });
            c.Gtin = norm;
        }
        else
        {
            var p = await _db.Products.FirstOrDefaultAsync(x => x.Id == productId && !x.Deleted);
            if (p == null) return Json(new { ok = false });
            p.Gtin = norm;
        }
        await _db.SaveChangesAsync();
        return Json(new { ok = true });
    }

    [HttpGet, Route("easy/scan")]
    public async Task<IActionResult> Scan(string mode = "find")
    {
        var m = await PageAsync<ScanModel>("scan_title", "/easy/catalog");
        m.Mode = mode == "count" ? "count" : "find";
        return View("Scan", m);
    }

    // ------------------------------------------------------------------------------------------ bulk edit --

    [HttpGet, Route("easy/bulk")]
    public async Task<IActionResult> Bulk(int[] ids)
    {
        ids = (ids ?? Array.Empty<int>()).Distinct().Take(500).ToArray();
        if (ids.Length == 0) { Flash("bulk_none", "info"); return LocalRedirect("/easy/products?sel=1"); }
        var m = await PageAsync<BulkModel>("bulk_title", "/easy/products?sel=1");
        m.Ids = ids;
        m.Names = await _db.Products.AsNoTracking().Where(p => ids.Contains(p.Id) && !p.Deleted).Select(p => p.Name).Take(6).ToListAsync();
        m.Categories = await CategoriesAsync();
        return View("Bulk", m);
    }

    private sealed class Snapshot
    {
        public int Id { get; set; }
        public decimal Price { get; set; }
        public bool Published { get; set; }
        public int Manage { get; set; }
        public int Stock { get; set; }
        public int LowAct { get; set; }
        public int? Cat { get; set; }
        public Dictionary<int, decimal?> ComboPrices { get; set; } = new();
        public Dictionary<int, int> ComboStocks { get; set; } = new();
        public Dictionary<int, bool> ComboAllow { get; set; } = new();
    }

    [HttpPost, Route("easy/bulk")]
    public async Task<IActionResult> BulkApply(int[] ids, string what, string priceMode, decimal? amount, string stockMode, int? stock, int category = 0)
    {
        ids = (ids ?? Array.Empty<int>()).Distinct().Take(500).ToArray();
        var ps = await _db.Products.Include(p => p.ProductCategories).Where(p => ids.Contains(p.Id) && !p.Deleted).ToListAsync();
        if (ps.Count == 0) return LocalRedirect("/easy/products");
        var combos = await _db.ProductVariantAttributeCombinations.Where(c => ids.Contains(c.ProductId)).ToListAsync();

        // Undo: remember the old values (kept 1 day, one step).
        var snap = ps.Select(p => new Snapshot
        {
            Id = p.Id, Price = p.Price, Published = p.Published, Manage = p.ManageInventoryMethodId, Stock = p.StockQuantity, LowAct = p.LowStockActivityId,
            Cat = p.ProductCategories.OrderBy(c => c.DisplayOrder).Select(c => (int?)c.CategoryId).FirstOrDefault(),
            ComboPrices = combos.Where(c => c.ProductId == p.Id).ToDictionary(c => c.Id, c => c.Price),
            ComboStocks = combos.Where(c => c.ProductId == p.Id).ToDictionary(c => c.Id, c => c.StockQuantity),
            ComboAllow = combos.Where(c => c.ProductId == p.Id).ToDictionary(c => c.Id, c => c.AllowOutOfStockOrders),
        }).ToList();
        var undoToken = SaveUndo(snap);

        switch (what)
        {
            case "price":
                if (amount is null || (priceMode == "set" && amount <= 0)) { Flash("bulk_need_amount", "err"); return LocalRedirect("/easy/bulk?" + string.Join("&", ids.Select(i => "ids=" + i))); }
                foreach (var p in ps)
                {
                    p.Price = CatalogCore.ApplyPriceChange(p.Price, priceMode, amount.Value);
                    if (priceMode != "set")
                        foreach (var c in combos.Where(c => c.ProductId == p.Id && c.Price.HasValue)) c.Price = CatalogCore.ApplyPriceChange(c.Price.Value, priceMode, amount.Value);
                    else
                        foreach (var c in combos.Where(c => c.ProductId == p.Id)) c.Price = null;
                    p.UpdatedOnUtc = DateTime.UtcNow;
                }
                break;
            case "stock":
                if (stockMode != "always" && stock is null) { Flash("bulk_need_amount", "err"); return LocalRedirect("/easy/bulk?" + string.Join("&", ids.Select(i => "ids=" + i))); }
                foreach (var p in ps)
                {
                    var pc = combos.Where(c => c.ProductId == p.Id).ToList();
                    if (p.ManageInventoryMethod == ManageInventoryMethod.ManageStockByAttributes && pc.Count > 0)
                    {
                        foreach (var c in pc)
                        {
                            if (stockMode == "always") { c.AllowOutOfStockOrders = true; continue; }
                            c.AllowOutOfStockOrders = false;
                            c.StockQuantity = Math.Max(0, stockMode == "add" ? c.StockQuantity + stock.Value : stock.Value);
                        }
                        await _db.SaveChangesAsync();
                        await _catalog.RefreshVariantProductAsync(p);
                    }
                    else if (stockMode == "always") p.ManageInventoryMethod = ManageInventoryMethod.DontManageStock;
                    else await _catalog.ChangeStockAsync(p, null, stockMode == "add" ? "add" : "set", stock.Value, _settings.AutoHideOutOfStock);
                }
                break;
            case "category":
                foreach (var p in ps) await _catalog.SetMainCategoryAsync(p.Id, category);
                break;
            case "show":
            case "hide":
                foreach (var p in ps)
                {
                    p.Published = what == "show";
                    if (what == "hide") p.LowStockActivity = LowStockActivity.Nothing; // owner-hidden stays hidden
                    else if (_settings.AutoHideOutOfStock) CatalogService.AutoHide(p);
                    p.UpdatedOnUtc = DateTime.UtcNow;
                }
                break;
            case "delete":
                _db.Products.RemoveRange(ps);
                break;
            default:
                return LocalRedirect("/easy/products");
        }
        await _db.SaveChangesAsync();
        TempData["easy_undo"] = what == "delete" ? "del:" + string.Join(",", ps.Select(p => p.Id)) : undoToken;
        Flash("bulk_done", "ok", ps.Count);
        return LocalRedirect("/easy/products");
    }

    private string SaveUndo(List<Snapshot> snap)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var d = Path.Combine(Path.GetTempPath(), "chitrio-easy-undo");
        Directory.CreateDirectory(d);
        System.IO.File.WriteAllText(Path.Combine(d, $"{Services.WorkContext.CurrentCustomer.Id}_{token}.json"), JsonSerializer.Serialize(snap));
        return token;
    }

    [HttpPost, Route("easy/bulk/undo")]
    public async Task<IActionResult> BulkUndo(string token, [FromServices] IProductService products)
    {
        if (token?.StartsWith("del:") == true)
        {
            var ids = token[4..].Split(',').Select(x => int.TryParse(x, out var i) ? i : 0).Where(i => i > 0).ToArray();
            await products.RestoreProductsAsync(ids, null);
            Flash("bulk_undone");
            return LocalRedirect("/easy/products");
        }
        if (token.IsEmpty() || !System.Text.RegularExpressions.Regex.IsMatch(token, "^[0-9a-f]{24}$")) return LocalRedirect("/easy/products");
        var f = Path.Combine(Path.GetTempPath(), "chitrio-easy-undo", $"{Services.WorkContext.CurrentCustomer.Id}_{token}.json");
        if (!System.IO.File.Exists(f)) { Flash("imp_err_expired", "err"); return LocalRedirect("/easy/products"); }
        var snap = JsonSerializer.Deserialize<List<Snapshot>>(System.IO.File.ReadAllText(f));
        System.IO.File.Delete(f);
        var ids2 = snap.Select(s => s.Id).ToArray();
        var ps = await _db.Products.Where(p => ids2.Contains(p.Id)).ToListAsync();
        var combos = await _db.ProductVariantAttributeCombinations.Where(c => ids2.Contains(c.ProductId)).ToListAsync();
        foreach (var s in snap)
        {
            var p = ps.FirstOrDefault(x => x.Id == s.Id);
            if (p == null) continue;
            p.Price = s.Price; p.Published = s.Published; p.ManageInventoryMethodId = s.Manage; p.StockQuantity = s.Stock; p.LowStockActivityId = s.LowAct;
            foreach (var c in combos.Where(c => c.ProductId == p.Id))
            {
                if (s.ComboPrices.TryGetValue(c.Id, out var cp)) c.Price = cp;
                if (s.ComboStocks.TryGetValue(c.Id, out var cs)) c.StockQuantity = cs;
                if (s.ComboAllow.TryGetValue(c.Id, out var ca)) c.AllowOutOfStockOrders = ca;
            }
            if (s.Cat.HasValue) await _catalog.SetMainCategoryAsync(p.Id, s.Cat.Value);
        }
        await _db.SaveChangesAsync();
        Flash("bulk_undone");
        return LocalRedirect("/easy/products");
    }
}
