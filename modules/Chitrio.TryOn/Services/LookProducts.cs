using System.IO;
using Chitrio.TryOn.Core;
using Chitrio.TryOn.Settings;
using Microsoft.EntityFrameworkCore;
using Smartstore.Core.Catalog.Products;
using Smartstore.Core.Common.Configuration;
using Smartstore.Core.Configuration;
using Smartstore.Core.Content.Media;
using Smartstore.Core.Data;

namespace Chitrio.TryOn.Services;

/// <summary>What the module needs to know about one product: its button, name, first photo and size in cm.</summary>
public sealed record LookProduct(int Id, string Name, LookMode Mode, string Placement, double WidthCm, double HeightCm, double DepthCm);

public class LookProducts
{
    private readonly SmartDbContext _db;
    private readonly IMediaService _media;
    private readonly ISettingService _settingService;
    private readonly MeasureSettings _measure;

    public LookProducts(SmartDbContext db, IMediaService media, ISettingService settingService, MeasureSettings measure)
    {
        _db = db;
        _media = media;
        _settingService = settingService;
        _measure = measure;
    }

    public async Task<LookProduct> GetAsync(int productId, TryOnSettings s)
    {
        var p = await _db.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == productId && !x.Deleted && x.Published);
        if (p == null) return null;
        var cats = await _db.ProductCategories.AsNoTracking().Where(x => x.ProductId == productId)
            .Select(x => new { x.CategoryId, x.Category.Name }).ToListAsync();
        string pick = p.GenericAttributes.Get<string>(LookCore.ProductModeKey);
        var mode = LookCore.ModeFor(pick, cats.Select(c => c.CategoryId), s.TryOnCategoryIds, s.RoomCategoryIds,
            p.Name, cats.Select(c => c.Name), s.TryOnEnabled, s.RoomEnabled);
        string unit = (await _db.MeasureDimensions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == _measure.BaseDimensionId))?.SystemKeyword;
        string placement = p.GenericAttributes.Get<string>(LookCore.ProductModeKey + ".Placement");
        return new LookProduct(p.Id, p.Name, mode, placement,
            LookCore.ToCm(p.Width, unit), LookCore.ToCm(p.Height, unit), LookCore.ToCm(p.Length, unit));
    }

    /// <summary>The product's first image, or null.</summary>
    public async Task<byte[]> FirstPhotoAsync(int productId)
    {
        var first = await _db.ProductMediaFiles.AsNoTracking().Include(x => x.MediaFile)
            .Where(x => x.ProductId == productId && x.MediaFile.MediaType == MediaType.Image)
            .OrderBy(x => x.DisplayOrder).FirstOrDefaultAsync();
        if (first == null) return null;
        var info = await _media.GetFileByIdAsync(first.MediaFileId);
        if (info == null) return null;
        await using var src = await info.OpenReadAsync();
        using var ms = new MemoryStream();
        await src.CopyToAsync(ms);
        return ms.Length is > 0 and <= 8 * 1024 * 1024 ? ms.ToArray() : null;
    }

    /// <summary>The store's token secret; made and saved on first use.</summary>
    public async Task<string> SecretAsync(TryOnSettings s, int storeId)
    {
        if (s.TokenSecret.HasValue() && s.TokenSecret.Length >= 32) return s.TokenSecret;
        s.TokenSecret = LookCore.NewSecret();
        await _settingService.ApplySettingAsync(s, x => x.TokenSecret, 0);
        await _db.SaveChangesAsync();
        return s.TokenSecret;
    }
}
