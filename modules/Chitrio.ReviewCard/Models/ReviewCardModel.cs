using Chitrio.ReviewCard.Services;

namespace Chitrio.ReviewCard.Models;

public class ConfigurationModel
{
    public string ReviewInput { get; set; }
    public string ShopName { get; set; }
    public string HindiLine { get; set; }
    public string EnglishLine { get; set; }
    public bool ShowOnStore { get; set; }
    public string StorePlace { get; set; } = "footer";

    // ---- display only ----
    public bool Hindi { get; set; }
    public bool IsIndia { get; set; } = true;
    public ReviewLinkResult Link { get; set; }
    public string CardShopName { get; set; }
    public string QrPath { get; set; }
    public int QrSize { get; set; }
    public string WaHindi { get; set; }
    public string WaHindiDeva { get; set; }
    public string WaEnglish { get; set; }
    public List<string> Problems { get; set; } = new();
}

/// <summary>Data the card renderer (reviewcard.js) draws from.</summary>
public class CardData
{
    public string Shop { get; set; }
    public string Hi { get; set; }
    public string En { get; set; }
    public string Url { get; set; }
    public bool OneTap { get; set; }
    public bool HindiUi { get; set; }
    public bool IsIndia { get; set; }
    public int QrSize { get; set; }
    public string QrPath { get; set; }
}

public class PrintModel
{
    public string Size { get; set; }
    public bool Hindi { get; set; }
    public CardData Card { get; set; }
}

public class ReviewLinkWidgetModel
{
    public string Url { get; set; }
    public string Line { get; set; }
    public string Button { get; set; }
    public string Note { get; set; }
}
