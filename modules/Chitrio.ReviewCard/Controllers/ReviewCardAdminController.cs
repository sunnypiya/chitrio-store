using Chitrio.ReviewCard.Models;
using Chitrio.ReviewCard.Services;
using Chitrio.ReviewCard.Settings;
using Microsoft.AspNetCore.Mvc;
using Smartstore.Core.Security;
using Smartstore.Web.Controllers;
using Smartstore.Web.Modelling.Settings;

namespace Chitrio.ReviewCard.Controllers;

/// <summary>
/// Shop admin page: Google review link -> printable QR counter card / table tent (A5, A6), WhatsApp message + image,
/// optional "review us" block on the shop pages. Nothing is sent from here: the shop prints and shares it itself.
/// </summary>
[Area("Admin")]
public class ReviewCardAdminController : ModuleController
{
    private static readonly string[] Places = { "footer", "orders" };
    private static readonly string[] Sizes = { "a6", "a5", "tent" };

    private readonly CardBuilder _cards;

    public ReviewCardAdminController(CardBuilder cards) => _cards = cards;

    [LoadSetting, AuthorizeAdmin]
    public async Task<IActionResult> Configure(ReviewCardSettings settings)
    {
        await _cards.ApplyDefaultsAsync(settings);
        var model = new ConfigurationModel
        {
            ReviewInput = settings.ReviewInput,
            ShopName = settings.ShopName,
            HindiLine = settings.HindiLine,
            EnglishLine = settings.EnglishLine,
            ShowOnStore = settings.ShowOnStore,
            StorePlace = Places.Contains(settings.StorePlace) ? settings.StorePlace : "footer"
        };
        await FillAsync(model, settings);
        return View(model);
    }

    [HttpPost, SaveSetting, AuthorizeAdmin]
    public async Task<IActionResult> Configure(ConfigurationModel model, ReviewCardSettings settings)
    {
        model ??= new ConfigurationModel();
        ModelState.Clear();
        var hindi = _cards.HindiUi;
        string L(string en, string hi) => hindi ? hi : en;

        var input = (model.ReviewInput ?? string.Empty).Trim();
        var link = ReviewLink.Resolve(input);
        if (input.Length > 0 && !link.Ok)
        {
            ModelState.AddModelError(nameof(model.ReviewInput), L(link.Error, link.ErrorHi));
        }

        var shop = ReviewText.Clean(model.ShopName, ReviewText.MaxShopName);
        var hi = ReviewText.Clean(model.HindiLine, ReviewText.MaxLine);
        var en = ReviewText.Clean(model.EnglishLine, ReviewText.MaxLine);

        var problems = ReviewText.FindPolicyProblems(shop + " \n " + hi + " \n " + en);
        if (problems.Count > 0)
        {
            ModelState.AddModelError(string.Empty, L(
                "Please change the wording. Google does not allow offering anything for a review or asking only happy customers. Remove: ",
                "कृपया शब्द बदलें। Google रिव्यू के बदले कुछ देने या सिर्फ़ ख़ुश ग्राहकों से रिव्यू माँगने की अनुमति नहीं देता। हटाएँ: ")
                + string.Join(", ", problems));
        }

        if (!ModelState.IsValid)
        {
            // Nothing is saved (SaveSetting only saves a valid post). Show the page again with what was typed.
            model.Problems = problems.ToList();
            await FillAsync(model, settings, link);
            return View(model);
        }

        settings.ReviewInput = input.NullEmpty();
        settings.ShopName = shop;
        settings.HindiLine = hi;
        settings.EnglishLine = en;
        settings.ShowOnStore = model.ShowOnStore && link.Ok;
        settings.StorePlace = Places.Contains(model.StorePlace) ? model.StorePlace : "footer";
        settings.Saved = true;

        if (model.ShowOnStore && !link.Ok)
        {
            NotifyWarning(L("Saved. The shop page block stays off until you add your Google review link.",
                "सेव हो गया। Google रिव्यू लिंक डालने तक दुकान के पेज पर ब्लॉक बंद रहेगा।"));
        }
        else
        {
            NotifySuccess(L("Saved. Your card is ready below.", "सेव हो गया। आपका कार्ड नीचे तैयार है।"));
        }

        return RedirectToAction(nameof(Configure));
    }

    /// <summary>Print page for one size (a6, a5, tent): the card fills the paper. Print -> "Save as PDF" gives the PDF.</summary>
    [LoadSetting, AuthorizeAdmin]
    public async Task<IActionResult> Print(ReviewCardSettings settings, string size = "a6")
    {
        size = (size ?? "a6").ToLowerInvariant();
        if (!Sizes.Contains(size)) size = "a6";
        var model = new PrintModel { Size = size, Card = await _cards.BuildAsync(settings), Hindi = _cards.HindiUi };
        return View(model);
    }

    private async Task FillAsync(ConfigurationModel model, ReviewCardSettings settings, ReviewLinkResult link = null)
    {
        model.Hindi = _cards.HindiUi;
        model.IsIndia = await _cards.IsIndiaAsync();
        model.Link = link ?? ReviewLink.Resolve(settings.ReviewInput);
        model.CardShopName = _cards.ShopName(settings);

        // The preview always shows what is SAVED (the card the print buttons make).
        var card = await _cards.BuildAsync(settings);
        model.QrPath = card.QrPath;
        model.QrSize = card.QrSize;
        var saved = ReviewLink.Resolve(settings.ReviewInput);
        if (saved.Ok)
        {
            model.WaHindi = ReviewText.WhatsAppHindi(card.Shop, saved.Url);
            model.WaHindiDeva = ReviewText.WhatsAppHindiDevanagari(card.Shop, saved.Url);
            model.WaEnglish = ReviewText.WhatsAppEnglish(card.Shop, saved.Url);
        }
        ViewBag.Card = card;
    }
}
