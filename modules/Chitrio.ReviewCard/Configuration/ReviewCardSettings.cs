using Smartstore.Core.Configuration;

namespace Chitrio.ReviewCard.Settings;

/// <summary>Per-store settings of the Google review card. Nothing here is sent anywhere: the shop prints and shares it itself.</summary>
public class ReviewCardSettings : ISettings
{
    /// <summary>What the owner typed: Google review link, Google Maps / Business Profile link, Place ID, or shop name + area.</summary>
    public string ReviewInput { get; set; }

    /// <summary>Name printed on the card. Empty = the store name.</summary>
    public string ShopName { get; set; }

    /// <summary>Hindi line on the card (Roman or Devanagari). Empty = no Hindi line.</summary>
    public string HindiLine { get; set; }

    /// <summary>English line on the card. Empty = no English line.</summary>
    public string EnglishLine { get; set; }

    /// <summary>False until the owner saves the page once (then empty lines stay empty on purpose).</summary>
    public bool Saved { get; set; }

    /// <summary>Show a small "review us on Google" block on the shop pages.</summary>
    public bool ShowOnStore { get; set; }

    /// <summary>footer = above the footer on every page; orders = only on the customer's own order page.</summary>
    public string StorePlace { get; set; } = "footer";
}
