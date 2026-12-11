using System.Text.RegularExpressions;
using Chitrio.ReviewCard.Models;
using Chitrio.ReviewCard.Settings;
using Smartstore.Core;
using Smartstore.Core.Configuration;
using Smartstore.Core.Stores;
using Smartstore.Imaging.Barcodes;

namespace Chitrio.ReviewCard.Services;

/// <summary>Builds the card data (wording, link, QR path) from the settings. Never throws: a broken QR = no QR, not a 500.</summary>
public class CardBuilder
{
    public const string CountryKey = "ChitrioLocaleSettings.CountryCode";

    private static readonly Regex ViewBoxRx = new("viewBox=\"0 0 (\\d+) (\\d+)\"", RegexOptions.CultureInvariant);
    private static readonly Regex PathRx = new("<path d=\"([^\"]*)\"", RegexOptions.CultureInvariant);

    private readonly IBarcodeEncoder _barcode;
    private readonly ISettingService _settingService;
    private readonly IStoreContext _storeContext;
    private readonly IWorkContext _workContext;

    public CardBuilder(IBarcodeEncoder barcode, ISettingService settingService, IStoreContext storeContext, IWorkContext workContext)
    {
        _barcode = barcode;
        _settingService = settingService;
        _storeContext = storeContext;
        _workContext = workContext;
    }

    public bool HindiUi => string.Equals(_workContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);

    /// <summary>India unless the shop's country pack says otherwise (same key the other Chitrio modules read).</summary>
    public async Task<bool> IsIndiaAsync()
    {
        try
        {
            var cc = await _settingService.GetSettingByKeyAsync<string>(CountryKey, null, 0);
            return string.IsNullOrWhiteSpace(cc) || cc.Trim().Equals("IN", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>Default wording until the owner saves the page once.</summary>
    public async Task ApplyDefaultsAsync(ReviewCardSettings s)
    {
        if (s.Saved) return;
        var india = await IsIndiaAsync();
        s.HindiLine = s.HindiLine.NullEmpty() ?? (india ? ReviewText.HindiLineRoman : null);
        s.EnglishLine = s.EnglishLine.NullEmpty() ?? ReviewText.EnglishLine;
    }

    public string ShopName(ReviewCardSettings s)
        => ReviewText.Clean(s.ShopName, ReviewText.MaxShopName) ?? ReviewText.Clean(_storeContext.CurrentStore?.Name, ReviewText.MaxShopName) ?? "Our shop";

    public async Task<CardData> BuildAsync(ReviewCardSettings s)
    {
        await ApplyDefaultsAsync(s);
        var link = ReviewLink.Resolve(s.ReviewInput);
        var card = new CardData
        {
            Shop = ShopName(s),
            Hi = ReviewText.Clean(s.HindiLine, ReviewText.MaxLine),
            En = ReviewText.Clean(s.EnglishLine, ReviewText.MaxLine),
            Url = link.Ok ? link.Url : null,
            OneTap = link.OneTap,
            HindiUi = HindiUi,
            IsIndia = await IsIndiaAsync()
        };
        if (card.Url != null)
        {
            (card.QrSize, card.QrPath) = Qr(card.Url);
        }
        return card;
    }

    /// <summary>QR modules as one SVG path (viewBox 0 0 size size, margin 0; the renderer adds the quiet zone).</summary>
    public (int Size, string Path) Qr(string url)
    {
        try
        {
            var svg = _barcode.EncodeBarcode(new BarcodePayload(url, BarcodeType.Qr)).GenerateSvg(new BarcodeSvgOptions { Margin = 0 });
            var vb = ViewBoxRx.Match(svg);
            var p = PathRx.Match(svg);
            if (!vb.Success || !p.Success) return (0, null);
            return (int.Parse(vb.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), p.Groups[1].Value);
        }
        catch
        {
            return (0, null);
        }
    }
}
