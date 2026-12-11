using Chitrio.ReviewCard.Models;
using Chitrio.ReviewCard.Services;
using Chitrio.ReviewCard.Settings;
using Microsoft.AspNetCore.Mvc;
using Smartstore.Web.Components;

namespace Chitrio.ReviewCard.Components;

public class ReviewLinkViewComponent : SmartViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        try
        {
            var s = await Services.SettingFactory.LoadSettingsAsync<ReviewCardSettings>(Services.StoreContext.CurrentStore.Id);
            var link = ReviewLink.Resolve(s.ReviewInput);
            if (!s.ShowOnStore || !link.Ok) return Empty();
            var hindi = string.Equals(Services.WorkContext.WorkingLanguage?.UniqueSeoCode, "hi", StringComparison.OrdinalIgnoreCase);
            var line = hindi
                ? ReviewText.Clean(s.HindiLine, ReviewText.MaxLine) ?? ReviewText.Clean(s.EnglishLine, ReviewText.MaxLine)
                : ReviewText.Clean(s.EnglishLine, ReviewText.MaxLine) ?? ReviewText.Clean(s.HindiLine, ReviewText.MaxLine);
            return View(new ReviewLinkWidgetModel
            {
                Url = link.Url,
                Line = line ?? (hindi ? "आपको हमारी सेवा कैसी लगी?" : "How was our service?"),
                Button = hindi ? "Google पर रिव्यू दें" : "Review us on Google",
                Note = hindi ? "अच्छा हो या ख़राब, हर सच्चा रिव्यू हमारे लिए ज़रूरी है।" : "Good or bad, every honest review helps us."
            });
        }
        catch
        {
            return Empty();
        }
    }
}
